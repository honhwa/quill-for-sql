using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Quill.LanguageServer.Completion;
using Quill.LanguageServer.Documents;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Handlers
{
    /// <summary>
    /// textDocument/completion and completionItem/resolve, plus Quill's connection and expansion messages:
    /// quill/setConnection (which server and database a document uses), quill/expandAtCaret (Tab expansions),
    /// quill/connectionStatus, quill/listDatabases, quill/refreshMetadata, and quill/refreshCompletion back to
    /// the client when metadata an incomplete list waited for has arrived.
    ///
    /// Requests run on the dispatcher thread and never wait for a database load: while metadata loads, the
    /// list has keywords and script names and is marked incomplete. Only an explicit expansion (reading an
    /// ALTER definition) and quill/listDatabases wait, with a bounded timeout.
    /// </summary>
    internal sealed class CompletionHandlers : ILspFeature
    {
        private static readonly LspCompletionList EmptyList = new LspCompletionList();
        private static readonly TimeSpan ListDatabasesWait = TimeSpan.FromSeconds(8);

        private readonly DocumentStore _documents;
        private readonly EngineHost _engine;
        private readonly ClientNotifier _client;
        private readonly Logger _log;
        private readonly MetadataCache _cache;

        // Dispatcher thread only.
        private readonly Dictionary<string, DocumentConnection> _connections = new Dictionary<string, DocumentConnection>(StringComparer.Ordinal);
        private readonly HashSet<string> _reported = new HashSet<string>(StringComparer.Ordinal);
        private int _listId;
        private object[] _documentation = Array.Empty<object>();

        // Incomplete lists per document, waiting for a load (dispatcher thread writes, loader threads read).
        private readonly object _pendingGate = new object();
        private readonly Dictionary<string, PendingList> _pending = new Dictionary<string, PendingList>(StringComparer.Ordinal);

        private LspServer _server;

        private sealed class PendingList
        {
            public RefreshCompletionParams Params;
            /// <summary>Connection key: any load on that server login refreshes the list.</summary>
            public string Key;
        }

        public CompletionHandlers(DocumentStore documents, EngineHost engine, ClientNotifier client, Logger log, IMetadataSource source = null, Action<Action> run = null)
        {
            _documents = documents;
            _engine = engine;
            _client = client;
            _log = log;
            _cache = new MetadataCache(source ?? new SqlMetadataSource(), () => _engine.Engine.Settings.Completion, log, run);
            _cache.Loaded += OnLoaded;
        }

        internal MetadataCache Cache => _cache;

        public void Register(LspServer server)
        {
            _server = server;
            server.OnRequest<CompletionParams, LspCompletionList>(Methods.Completion, Complete);
            server.OnRequest<LspCompletionItem, LspCompletionItem>(Methods.CompletionResolve, Resolve);
            server.OnNotification<SetConnectionParams>(Methods.SetConnection, SetConnection);
            server.OnRequest<ExpandAtCaretParams, ExpandAtCaretResult>(Methods.ExpandAtCaret, Expand);
            server.OnRequest<ConnectionStatusParams, ConnectionStatus>(Methods.ConnectionStatus, Status);
            server.OnRequest<ListDatabasesParams, ListDatabasesResult>(Methods.ListDatabases, ListDatabases);
            server.OnRequest(Methods.RefreshMetadata, RefreshMetadata);
        }

        public void AddCapabilities(ServerCapabilities capabilities)
        {
            // "." for alias./schema., " " for FROM/JOIN/ON/EXEC/...; the handler decides whether a list is worth
            // showing and answers with an empty one otherwise.
            capabilities.CompletionProvider = new CompletionOptions { TriggerCharacters = new[] { ".", " " }, ResolveProvider = true };
        }

        // ------------------------------------------------------------------ completion

        internal LspCompletionList Complete(CompletionParams p)
        {
            var doc = _documents.Get(p.TextDocument);
            if (p.Position == null) throw RpcException.InvalidParams("position is required");
            var engine = _engine.Engine;
            var settings = engine.Settings.Completion ?? new CompletionSettings();
            if (!settings.Enabled) return EmptyList;

            string text = doc.Text;
            int caret = doc.Lines.ToOffset(p.Position);
            int trigger = p.Context?.TriggerKind ?? CompletionTriggerKind.Invoked;
            bool byCharacter = trigger == CompletionTriggerKind.TriggerCharacter;
            bool afterKeyword = false;
            if (byCharacter)
            {
                if (!settings.AutoListMembers) return EmptyList;
                if (p.Context.TriggerCharacter == ".")
                {
                    if (!CompletionTriggers.AfterDot(text, caret)) return EmptyList;
                }
                else if (p.Context.TriggerCharacter == " ")
                {
                    if (!CompletionTriggers.AfterKeyword(text, caret)) return EmptyList;
                    afterKeyword = true;
                }
            }

            var md = Metadata(engine, doc, caret, fetchDefinitions: false);
            var list = engine.Complete(text, caret, md);
            if (afterKeyword && !CompletionTriggers.IsKeywordClause(list.Clause)) return EmptyList;

            // Tab expansions are offered as the first item; only "*" before the caret, an ALTER target or an EXEC
            // procedure name can expand.
            ExpansionEdit expansion = null;
            if (!byCharacter && ((caret > 0 && text[caret - 1] == '*') || list.Clause == "AlterTarget"
                || (list.Clause == "ExecTarget" && engine.ExpansionAt(text, caret, md) == ExpansionKind.Parameters)))
                expansion = engine.ExpandAtCaret(text, caret, md);

            bool incomplete = md?.Pending ?? false;
            TrackPending(doc, p.Position, md, incomplete);
            if (list.IsEmpty && expansion == null) return incomplete ? new LspCompletionList { IsIncomplete = true } : EmptyList;

            var result = CompletionConverter.Convert(doc, caret, list, expansion, settings, incomplete, ++_listId, engine);
            _documentation = result.Documentation;
            _log.Trace($"completion: {result.List.Items.Count} items, clause {list.Clause}{(incomplete ? ", incomplete" : "")}");
            return result.List;
        }

        internal LspCompletionItem Resolve(LspCompletionItem item)
        {
            if (item.Data is JsonElement data && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 2
                && data[0].TryGetInt32(out int listId) && data[1].TryGetInt32(out int index)
                && listId == _listId && index >= 0 && index < _documentation.Length && _documentation[index] != null)
            {
                item.Documentation = _documentation[index];
            }
            return item;
        }

        private void TrackPending(TextDocument doc, Position position, DocumentMetadata md, bool incomplete)
        {
            lock (_pendingGate)
            {
                if (!incomplete)
                {
                    _pending.Remove(doc.Uri);
                    return;
                }
                _pending[doc.Uri] = new PendingList
                {
                    Params = new RefreshCompletionParams
                    {
                        TextDocument = new VersionedTextDocumentIdentifier { Uri = doc.Uri, Version = doc.Version },
                        Position = new Position(position.Line, position.Character),
                    },
                    Key = md.Connection.Key,
                };
            }
        }

        /// <summary>Loader thread: report the load, and ask the client to refresh lists that waited for it.</summary>
        private void OnLoaded(MetadataLoadedEventArgs e)
        {
            // The database list: nothing to report, but lists that offered databases can now be completed.
            if (e.Database == null)
            {
                if (e.Success) RefreshPending(e.Connection.Key);
                return;
            }
            if (!e.Success)
            {
                _client.Status($"Could not load the objects of {e.Database}: {e.Message}", false);
                _client.Log(MessageType.Warning, $"Quill completion: loading {e.Connection}/{e.Database} failed: {e.Message}");
                return;
            }
            if (e.FirstLoad) _client.Status($"Loaded {e.Database}: {e.Message}", true);
            RefreshPending(e.Connection.Key);
        }

        private void RefreshPending(string connectionKey)
        {
            List<RefreshCompletionParams> refresh;
            lock (_pendingGate)
            {
                var due = _pending.Where(kv => kv.Value.Key == connectionKey).ToList();
                foreach (var kv in due) _pending.Remove(kv.Key);
                refresh = due.Select(kv => kv.Value.Params).ToList();
            }
            foreach (var r in refresh) _server?.SendNotification(Methods.RefreshCompletion, r);
        }

        // ------------------------------------------------------------------ expansion

        internal ExpandAtCaretResult Expand(ExpandAtCaretParams p)
        {
            var doc = _documents.Get(p.TextDocument);
            if (p.Position == null) throw RpcException.InvalidParams("position is required");
            var engine = _engine.Engine;
            string text = doc.Text;
            int caret = doc.Lines.ToOffset(p.Position);
            var md = Metadata(engine, doc, caret, fetchDefinitions: true);
            var edit = engine.ExpandAtCaret(text, caret, md);
            if (edit == null)
            {
                if (md?.DefinitionError != null) _client.Status("Could not read the definition: " + md.DefinitionError, false);
                else if (md != null && md.Pending) _client.Status("Database objects are still loading; try again in a moment", false);
                return null;
            }
            if (edit.Start < 0 || edit.Length < 0 || edit.Start + edit.Length > text.Length)
            {
                _log.Error($"Ignoring an expansion outside the document: {edit} (document length {text.Length})");
                return null;
            }

            string after = text.Substring(0, edit.Start) + edit.NewText + text.Substring(edit.Start + edit.Length);
            return new ExpandAtCaretResult
            {
                Edit = doc.Lines.ToEdit(edit.Start, edit.Start + edit.Length, edit.NewText),
                Caret = new LineIndex(after).ToPosition(edit.Caret),
            };
        }

        // ------------------------------------------------------------------ connections

        internal void SetConnection(SetConnectionParams p)
        {
            if (string.IsNullOrEmpty(p.Uri)) return;
            string name = DisplayName(p.Uri);
            DocumentConnection connection;
            try
            {
                connection = DocumentConnection.From(p);
            }
            catch (ArgumentException ex)
            {
                _log.Warn($"Completion: ignoring the connection for {name} from {p.Source}: {ex.Message}");
                connection = null;
            }

            _connections.TryGetValue(p.Uri, out var previous);
            if (connection == null)
            {
                if (_connections.Remove(p.Uri)) _log.Info($"Completion: {name} has no connection");
                return;
            }
            _connections[p.Uri] = connection;
            if (previous == null || previous.Key != connection.Key || previous.Database != connection.Database || previous.Source != connection.Source)
            {
                _log.Info($"Completion: {name} uses {connection}, database {Show(connection.Database)} (from {Show(connection.Source)})");
                if (connection.SkippedKeywords.Count > 0)
                    _log.Warn("Completion: connection string keywords this SqlClient does not know were left out: " + string.Join(", ", connection.SkippedKeywords));
            }

            if (!connection.Supported)
            {
                if (_reported.Add("unsupported|" + connection.Key))
                    _client.Log(MessageType.Warning, $"Quill completion: {connection}: {connection.UnsupportedReason}; only keywords and names from the script are listed.");
                return;
            }

            // Warm the cache: the database the document starts in, and the server's database list.
            var doc = _documents.TryGet(p.Uri);
            string database = doc != null ? DatabaseFor(_engine.Engine, doc.Text, doc.Text.Length, connection) : DatabaseFor(null, null, 0, connection);
            _cache.GetModel(connection, database, out _);
            _cache.GetDatabaseNames(connection, out _);
        }

        internal ConnectionStatus Status(ConnectionStatusParams p)
        {
            var doc = _documents.Get(p.TextDocument);
            if (!_connections.TryGetValue(doc.Uri, out var c)) return new ConnectionStatus { State = "none" };
            var status = new ConnectionStatus
            {
                Server = c.Server,
                Authentication = c.Authentication,
                User = c.User,
                Source = c.Source,
            };
            if (!c.Supported)
            {
                status.State = "unsupported";
                status.Database = c.Database;
                status.Message = c.UnsupportedReason;
                return status;
            }
            int caret = p.Position != null ? doc.Lines.ToOffset(p.Position) : doc.Text.Length;
            status.Database = DatabaseFor(_engine.Engine, doc.Text, caret, c);
            var model = _cache.GetModel(c, status.Database, out var state);
            status.State = state.ToString().ToLowerInvariant();
            if (model != null)
            {
                status.Objects = model.Objects.Count;
                status.Columns = model.Objects.Sum(o => o.Columns.Count);
            }
            if (state == MetadataState.Failed) status.Message = _cache.ErrorOf(c, status.Database);
            return status;
        }

        private ListDatabasesResult ListDatabases(ListDatabasesParams p)
        {
            if (string.IsNullOrWhiteSpace(p.Server)) throw RpcException.InvalidParams("server is required");
            var c = DocumentConnection.From(new SetConnectionParams { Server = p.Server, Authentication = DocumentConnection.Integrated, Source = "listDatabases" });
            var names = _cache.WaitForDatabaseNames(c, ListDatabasesWait, out var error);
            return new ListDatabasesResult { Databases = names ?? new List<string>(), Error = error };
        }

        internal bool RefreshMetadata()
        {
            _cache.Clear();
            _log.Info("Completion: metadata cache cleared");
            // Start reloading what open documents use, so the next list does not have to wait.
            foreach (var kv in _connections)
            {
                if (!kv.Value.Supported) continue;
                var doc = _documents.TryGet(kv.Key);
                if (doc == null) continue;
                _cache.GetModel(kv.Value, DatabaseFor(_engine.Engine, doc.Text, doc.Text.Length, kv.Value), out _);
            }
            return true;
        }

        // ------------------------------------------------------------------ helpers

        private DocumentMetadata Metadata(QuillEngine engine, TextDocument doc, int caret, bool fetchDefinitions)
        {
            if (!_connections.TryGetValue(doc.Uri, out var c) || !c.Supported) return null;
            return new DocumentMetadata(_cache, c, DatabaseFor(engine, doc.Text, caret, c), fetchDefinitions);
        }

        /// <summary>A USE before the caret, else the connection's database, else master (as in SSMS).</summary>
        private static string DatabaseFor(QuillEngine engine, string text, int caret, DocumentConnection c)
        {
            string db = engine != null && text != null ? engine.DatabaseInUse(text, caret) : null;
            if (string.IsNullOrEmpty(db)) db = c.Database;
            return string.IsNullOrEmpty(db) ? "master" : db;
        }

        private static string Show(string value) => string.IsNullOrEmpty(value) ? "(default)" : value;

        private static string DisplayName(string uri) =>
            Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile ? parsed.LocalPath : uri;
    }
}

using System.Collections.Generic;
using System.Linq;
using Quill.Core;
using Quill.Core.Completion;
using Quill.LanguageServer.Documents;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Handlers
{
    /// <summary>
    /// textDocument/prepareRename and textDocument/rename (F2, Rename Symbol) for table aliases: on the alias where
    /// it is declared or on any reference to it (c.Name, update c). Core decides which references bind to it
    /// (scopes, subqueries, CTEs, UNION members) and refuses a name that is malformed or already means something
    /// in the query; that message is what the client shows.
    /// </summary>
    internal sealed class RenameHandlers : ILspFeature
    {
        private readonly DocumentStore _documents;
        private readonly EngineHost _engine;
        private readonly Logger _log;

        public RenameHandlers(DocumentStore documents, EngineHost engine, Logger log)
        {
            _documents = documents;
            _engine = engine;
            _log = log;
        }

        public void Register(LspServer server)
        {
            server.OnRequest<PrepareRenameParams, PrepareRenameResult>(Methods.PrepareRename, Prepare);
            server.OnRequest<RenameParams, WorkspaceEdit>(Methods.Rename, Rename);
        }

        public void AddCapabilities(ServerCapabilities capabilities)
        {
            capabilities.RenameProvider = new RenameOptions { PrepareProvider = true };
        }

        internal PrepareRenameResult Prepare(PrepareRenameParams p)
        {
            var (doc, offset) = Locate(p.TextDocument, p.Position);
            var alias = Alias(doc, offset);
            // The token under the caret: the declaration or the reference the rename starts from.
            var spans = new[] { alias.Declaration }.Concat(alias.References);
            var at = spans.FirstOrDefault(s => s.Start <= offset && offset <= s.End);
            if (at.Length == 0) at = alias.Declaration;
            return new PrepareRenameResult { Range = doc.Lines.ToRange(at.Start, at.End), Placeholder = alias.OldName };
        }

        internal WorkspaceEdit Rename(RenameParams p)
        {
            var (doc, offset) = Locate(p.TextDocument, p.Position);
            var alias = Alias(doc, offset);
            var result = alias.RenameTo(p.NewName);
            if (!result.Success) throw RpcException.RequestFailed(result.Error);
            var edits = result.Edits.Select(e => doc.Lines.ToEdit(e.Start, e.Start + e.Length, e.NewText)).ToArray();
            _log.Info($"rename alias {alias.OldName} -> {result.NewName}: {edits.Length} edits");
            return new WorkspaceEdit { Changes = new Dictionary<string, LspTextEdit[]> { [doc.Uri] = edits } };
        }

        private (TextDocument doc, int offset) Locate(TextDocumentIdentifier id, Position position)
        {
            var doc = _documents.Get(id);
            if (position == null) throw RpcException.InvalidParams("position is required");
            return (doc, doc.Lines.ToOffset(position));
        }

        private AliasRename Alias(TextDocument doc, int offset) =>
            _engine.Engine.AliasAt(doc.Text, offset) ?? throw RpcException.RequestFailed("Quill renames table aliases; put the cursor on one (where it is declared or in c.Column).");
    }
}

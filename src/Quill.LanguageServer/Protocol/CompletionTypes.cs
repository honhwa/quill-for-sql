using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Quill.LanguageServer.Protocol
{
    // ---------------------------------------------------------------- LSP completion (3.17 subset)

    internal sealed class CompletionOptions
    {
        public string[] TriggerCharacters { get; set; }
        public bool? ResolveProvider { get; set; }
    }

    internal static class CompletionTriggerKind
    {
        /// <summary>Typing a word (quick suggestions) or Ctrl+Space.</summary>
        public const int Invoked = 1;
        public const int TriggerCharacter = 2;
        /// <summary>Re-request while the previous list was incomplete.</summary>
        public const int TriggerForIncompleteCompletions = 3;
    }

    internal sealed class CompletionContext
    {
        public int TriggerKind { get; set; }
        public string TriggerCharacter { get; set; }
    }

    internal sealed class CompletionParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        public Position Position { get; set; }
        public CompletionContext Context { get; set; }
    }

    internal sealed class LspCompletionList
    {
        /// <summary>Always written: the client re-requests on the next keystroke while this is true.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public bool IsIncomplete { get; set; }
        public List<LspCompletionItem> Items { get; set; } = new List<LspCompletionItem>();
    }

    internal static class LspCompletionItemKind
    {
        public const int Text = 1;
        public const int Method = 2;
        public const int Function = 3;
        public const int Field = 5;
        public const int Variable = 6;
        public const int Class = 7;
        public const int Interface = 8;
        public const int Module = 9;
        public const int Value = 12;
        public const int Keyword = 14;
        public const int Snippet = 15;
        public const int Reference = 18;
        public const int Folder = 19;
        public const int Struct = 22;
        public const int Event = 23;
    }

    internal static class InsertTextFormat
    {
        public const int PlainText = 1;
        public const int Snippet = 2;
    }

    internal static class InsertTextMode
    {
        /// <summary>Insert the text exactly as sent (no re-indenting of the lines after the first).</summary>
        public const int AsIs = 1;
    }

    internal sealed class LspCompletionItem
    {
        public string Label { get; set; }
        public int? Kind { get; set; }
        public string Detail { get; set; }
        /// <summary>A string or a <see cref="MarkupContent"/>.</summary>
        public object Documentation { get; set; }
        public bool? Preselect { get; set; }
        public string SortText { get; set; }
        public string FilterText { get; set; }
        public int? InsertTextFormat { get; set; }
        public int? InsertTextMode { get; set; }
        public LspTextEdit TextEdit { get; set; }
        public LspCommand Command { get; set; }
        /// <summary>Echoed back by completionItem/resolve. Read as a JsonElement.</summary>
        public object Data { get; set; }
    }

    internal sealed class MarkupContent
    {
        public const string PlainText = "plaintext";
        public const string Markdown = "markdown";

        public string Kind { get; set; }
        public string Value { get; set; }
    }

    internal sealed class LspCommand
    {
        public string Title { get; set; }
        public string Command { get; set; }
        public object[] Arguments { get; set; }
    }

    // ---------------------------------------------------------------- Quill: connections and metadata
    // Keep in sync with hosts/vscode/src/protocol.ts.

    /// <summary>
    /// quill/setConnection (client to server): the server and database a document's completion uses.
    /// Either <see cref="ConnectionString"/> (handed over at runtime by the mssql extension or Azure Data
    /// Studio; never stored, never logged) or the separate fields (Windows authentication only).
    /// A null or empty <see cref="Server"/> and connection string clears the document's connection.
    /// </summary>
    internal sealed class SetConnectionParams
    {
        public string Uri { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        /// <summary>"integrated" (default), "sqlLogin", or what the source reported (e.g. "AzureMFA").</summary>
        public string Authentication { get; set; }
        public string User { get; set; }
        public bool? Encrypt { get; set; }
        public bool? TrustServerCertificate { get; set; }
        public string ConnectionString { get; set; }
        /// <summary>Where it came from, for the log and status: mssql, azdata, file, settings.</summary>
        public string Source { get; set; }
    }

    /// <summary>quill/expandAtCaret params: Tab expansion at a position ("*" to columns, ALTER definition).</summary>
    internal sealed class ExpandAtCaretParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        public Position Position { get; set; }
    }

    /// <summary>quill/expandAtCaret result (null when nothing expands): the edit and where the caret goes after it.</summary>
    internal sealed class ExpandAtCaretResult
    {
        public LspTextEdit Edit { get; set; }
        public Position Caret { get; set; }
    }

    /// <summary>quill/connectionStatus params; <see cref="Position"/> lets a USE before it pick the database.</summary>
    internal sealed class ConnectionStatusParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        public Position Position { get; set; }
    }

    /// <summary>quill/connectionStatus result: what completion in a document is connected to.</summary>
    internal sealed class ConnectionStatus
    {
        /// <summary>none, unsupported, loading, loaded, failed, excluded.</summary>
        public string State { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        public string Authentication { get; set; }
        public string User { get; set; }
        public string Source { get; set; }
        public int Objects { get; set; }
        public int Columns { get; set; }
        public string Message { get; set; }
    }

    /// <summary>quill/listDatabases params: a server reached with Windows authentication.</summary>
    internal sealed class ListDatabasesParams
    {
        public string Server { get; set; }
    }

    internal sealed class ListDatabasesResult
    {
        public List<string> Databases { get; set; } = new List<string>();
        public string Error { get; set; }
    }

    /// <summary>
    /// quill/refreshCompletion (server to client): metadata that an open, incomplete list was waiting for
    /// has arrived. The client asks for the list again if the document and caret have not changed.
    /// </summary>
    internal sealed class RefreshCompletionParams
    {
        public VersionedTextDocumentIdentifier TextDocument { get; set; }
        public Position Position { get; set; }
    }
}

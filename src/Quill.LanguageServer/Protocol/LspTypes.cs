using System.Collections.Generic;

namespace Quill.LanguageServer.Protocol
{
    // The subset of LSP 3.17 types the server uses. Property names map to camelCase on the wire
    // (RpcJson.Options); unknown incoming members are ignored, null outgoing members are omitted.

    // ---------------------------------------------------------------- basics

    /// <summary>Zero-based line and UTF-16 code unit offset within the line.</summary>
    internal sealed class Position
    {
        public Position() { }
        public Position(int line, int character) { Line = line; Character = character; }

        public int Line { get; set; }
        public int Character { get; set; }
    }

    internal sealed class Range
    {
        public Range() { }
        public Range(Position start, Position end) { Start = start; End = end; }

        public Position Start { get; set; }
        public Position End { get; set; }
    }

    internal sealed class LspTextEdit
    {
        public Range Range { get; set; }
        public string NewText { get; set; }
    }

    internal sealed class TextDocumentIdentifier
    {
        public string Uri { get; set; }
    }

    internal sealed class VersionedTextDocumentIdentifier
    {
        public string Uri { get; set; }
        public int? Version { get; set; }
    }

    internal sealed class TextDocumentItem
    {
        public string Uri { get; set; }
        public string LanguageId { get; set; }
        public int Version { get; set; }
        public string Text { get; set; }
    }

    // ---------------------------------------------------------------- lifecycle

    internal sealed class InitializeParams
    {
        public int? ProcessId { get; set; }
        public ClientInfo ClientInfo { get; set; }
        public QuillInitializationOptions InitializationOptions { get; set; }
    }

    internal sealed class ClientInfo
    {
        public string Name { get; set; }
        public string Version { get; set; }
    }

    /// <summary>Sent by the Quill client as initializationOptions.</summary>
    internal sealed class QuillInitializationOptions
    {
        /// <summary>Overrides the settings directory (otherwise QUILL_HOME or %APPDATA%\Quill).</summary>
        public string SettingsDirectory { get; set; }
    }

    internal sealed class InitializeResult
    {
        public ServerCapabilities Capabilities { get; set; }
        public ServerInfo ServerInfo { get; set; }
    }

    internal sealed class ServerInfo
    {
        public string Name { get; set; }
        public string Version { get; set; }
    }

    internal sealed class ServerCapabilities
    {
        public TextDocumentSyncOptions TextDocumentSync { get; set; }
        public bool? DocumentFormattingProvider { get; set; }
        public bool? DocumentRangeFormattingProvider { get; set; }
        public DocumentOnTypeFormattingOptions DocumentOnTypeFormattingProvider { get; set; }
        public CompletionOptions CompletionProvider { get; set; }
        public RenameOptions RenameProvider { get; set; }
    }

    internal sealed class RenameOptions
    {
        /// <summary>The client asks textDocument/prepareRename first (what is renamable, and its current name).</summary>
        public bool PrepareProvider { get; set; }
    }

    internal static class TextDocumentSyncKind
    {
        public const int None = 0;
        public const int Full = 1;
        public const int Incremental = 2;
    }

    internal sealed class TextDocumentSyncOptions
    {
        public bool OpenClose { get; set; }
        public int Change { get; set; }
    }

    internal sealed class DocumentOnTypeFormattingOptions
    {
        public string FirstTriggerCharacter { get; set; }
        public string[] MoreTriggerCharacter { get; set; }
    }

    // ---------------------------------------------------------------- document sync

    internal sealed class DidOpenTextDocumentParams
    {
        public TextDocumentItem TextDocument { get; set; }
    }

    internal sealed class DidChangeTextDocumentParams
    {
        public VersionedTextDocumentIdentifier TextDocument { get; set; }
        public List<TextDocumentContentChangeEvent> ContentChanges { get; set; }
    }

    /// <summary>Full text when <see cref="Range"/> is null, otherwise a replacement of that range.</summary>
    internal sealed class TextDocumentContentChangeEvent
    {
        public Range Range { get; set; }
        public string Text { get; set; }
    }

    internal sealed class DidCloseTextDocumentParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
    }

    // ---------------------------------------------------------------- formatting

    // FormattingOptions (tabSize, insertSpaces, ...) are not bound: the Quill profile decides layout.

    internal sealed class DocumentFormattingParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
    }

    internal sealed class DocumentRangeFormattingParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        public Range Range { get; set; }
    }

    internal sealed class DocumentOnTypeFormattingParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        /// <summary>The position after the typed character.</summary>
        public Position Position { get; set; }
        public string Ch { get; set; }
    }

    // ---------------------------------------------------------------- rename

    internal sealed class PrepareRenameParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        public Position Position { get; set; }
    }

    internal sealed class PrepareRenameResult
    {
        public Range Range { get; set; }
        public string Placeholder { get; set; }
    }

    internal sealed class RenameParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        public Position Position { get; set; }
        public string NewName { get; set; }
    }

    internal sealed class WorkspaceEdit
    {
        /// <summary>Edits per document uri (keys are written as they are, not camel-cased).</summary>
        public Dictionary<string, LspTextEdit[]> Changes { get; set; }
    }

    // ---------------------------------------------------------------- window

    internal enum MessageType
    {
        Error = 1,
        Warning = 2,
        Info = 3,
        Log = 4,
    }

    internal sealed class LogMessageParams
    {
        public MessageType Type { get; set; }
        public string Message { get; set; }
    }
}

namespace Quill.LanguageServer.Protocol
{
    /// <summary>Method names, standard LSP and Quill's own (quill/*).</summary>
    internal static class Methods
    {
        // Lifecycle
        public const string Initialize = "initialize";
        public const string Initialized = "initialized";
        public const string Shutdown = "shutdown";
        public const string Exit = "exit";

        // Document sync
        public const string DidOpen = "textDocument/didOpen";
        public const string DidChange = "textDocument/didChange";
        public const string DidClose = "textDocument/didClose";

        // Formatting
        public const string Formatting = "textDocument/formatting";
        public const string RangeFormatting = "textDocument/rangeFormatting";
        public const string OnTypeFormatting = "textDocument/onTypeFormatting";

        // Server to client
        public const string LogMessage = "window/logMessage";

        // Quill extensions
        public const string FormatStatement = "quill/formatStatement";
        public const string SettingsInfo = "quill/settingsInfo";
        public const string EnsureSettingsFile = "quill/ensureSettingsFile";
        public const string Reload = "quill/reload";
        public const string Status = "quill/status";
    }
}

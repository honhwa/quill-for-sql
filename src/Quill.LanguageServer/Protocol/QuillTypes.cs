using System.Text.Json.Serialization;

namespace Quill.LanguageServer.Protocol
{
    // Quill's own messages (quill/*). Keep in sync with hosts/vscode/src/protocol.ts.

    /// <summary>quill/formatStatement params: format the innermost statement at a position.</summary>
    internal sealed class FormatStatementParams
    {
        public TextDocumentIdentifier TextDocument { get; set; }
        public Position Position { get; set; }
    }

    /// <summary>Result of quill/settingsInfo, quill/ensureSettingsFile and quill/reload.</summary>
    internal sealed class SettingsInfo
    {
        /// <summary>The settings directory in use.</summary>
        public string Directory { get; set; }
        public string SettingsPath { get; set; }
        /// <summary>Path of the active profile's file (it may not exist: "Default" is built in).</summary>
        public string ProfilePath { get; set; }
        public string ActiveProfile { get; set; }
        /// <summary>Error from the last load of settings.json or the profile, or null.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string LastError { get; set; }
    }

    /// <summary>quill/status: one line for the client's status bar, sent after each format and settings reload.</summary>
    internal sealed class StatusParams
    {
        public string Message { get; set; }
        public bool Success { get; set; }
    }
}

using System;
using Quill.Core;
using Quill.LanguageServer.Documents;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Handlers
{
    /// <summary>
    /// textDocument/formatting, rangeFormatting, onTypeFormatting (";" formats the statement; space, Enter,
    /// '(', ')' and ',' give the word before them keyword case) and quill/formatStatement.
    /// Each maps an LSP position or range to offsets, calls the engine, and turns the single Core edit
    /// into an LSP TextEdit. Range semantics (widening to whole statements, which is what makes
    /// VSCodeVim's = and == work) live in Core.
    /// </summary>
    internal sealed class FormattingHandlers : ILspFeature
    {
        private static readonly LspTextEdit[] NoEdits = Array.Empty<LspTextEdit>();

        private readonly DocumentStore _documents;
        private readonly EngineHost _engine;
        private readonly ClientNotifier _client;
        private readonly Logger _log;

        public FormattingHandlers(DocumentStore documents, EngineHost engine, ClientNotifier client, Logger log)
        {
            _documents = documents;
            _engine = engine;
            _client = client;
            _log = log;
        }

        public void Register(LspServer server)
        {
            server.OnRequest<DocumentFormattingParams, LspTextEdit[]>(Methods.Formatting, FormatDocument);
            server.OnRequest<DocumentRangeFormattingParams, LspTextEdit[]>(Methods.RangeFormatting, FormatRange);
            server.OnRequest<DocumentOnTypeFormattingParams, LspTextEdit[]>(Methods.OnTypeFormatting, FormatOnType);
            server.OnRequest<FormatStatementParams, LspTextEdit[]>(Methods.FormatStatement, FormatStatement);
        }

        public void AddCapabilities(ServerCapabilities capabilities)
        {
            capabilities.DocumentFormattingProvider = true;
            capabilities.DocumentRangeFormattingProvider = true;
            // The extra triggers serve keyword case while typing; the setting is checked per request, so it can
            // change without re-registering. VS Code only sends these when editor.formatOnType is on.
            capabilities.DocumentOnTypeFormattingProvider = new DocumentOnTypeFormattingOptions
            {
                FirstTriggerCharacter = ";",
                MoreTriggerCharacter = new[] { " ", "\n", "(", ")", "," },
            };
        }

        private LspTextEdit[] FormatDocument(DocumentFormattingParams p)
        {
            var doc = _documents.Get(p.TextDocument);
            var engine = _engine.Engine;
            return Complete(doc, engine, engine.FormatDocument(doc.Text), explicitRequest: true);
        }

        private LspTextEdit[] FormatRange(DocumentRangeFormattingParams p)
        {
            var doc = _documents.Get(p.TextDocument);
            if (p.Range?.Start == null || p.Range.End == null) throw RpcException.InvalidParams("range is required");
            int start = doc.Lines.ToOffset(p.Range.Start);
            int end = doc.Lines.ToOffset(p.Range.End);
            if (end < start) (start, end) = (end, start);
            var engine = _engine.Engine;
            return Complete(doc, engine, engine.FormatRange(doc.Text, start, end - start), explicitRequest: true);
        }

        private LspTextEdit[] FormatOnType(DocumentOnTypeFormattingParams p)
        {
            var engine = _engine.Engine;
            bool statement = engine.Settings.Formatting.FormatOnSemicolon && p.Ch == ";";
            if (!statement && !engine.Settings.Formatting.FormatWordsWhileTyping) return NoEdits;
            if (p.Position == null) throw RpcException.InvalidParams("position is required");

            // The position is just after the typed character (for Enter: after the new line's indentation).
            var doc = _documents.Get(p.TextDocument);
            int caret = doc.Lines.ToOffset(p.Position);
            if (!statement) return CaseWord(doc, caret);

            int semicolon = caret - 1;
            if (semicolon < 0 || doc.Text[semicolon] != ';') return NoEdits;

            // Typing is not an explicit request: stay quiet unless something happened.
            return Complete(doc, engine, engine.FormatCompletedStatement(doc.Text, semicolon), explicitRequest: false);
        }

        /// <summary>Keyword case while typing: recases the word before the typed character, silently.</summary>
        private LspTextEdit[] CaseWord(TextDocument doc, int caret)
        {
            if (caret <= 0 || caret > doc.Text.Length) return NoEdits;
            var edit = _engine.Engine.CaseWordBeforeCaret(doc.Text, caret);
            if (!edit.HasValue) return NoEdits;
            var edits = ToLspEdits(doc, edit, out var invalidEdit);
            if (invalidEdit != null) _log.Error(invalidEdit);
            return edits;
        }

        private LspTextEdit[] FormatStatement(FormatStatementParams p)
        {
            var doc = _documents.Get(p.TextDocument);
            if (p.Position == null) throw RpcException.InvalidParams("position is required");
            var engine = _engine.Engine;
            return Complete(doc, engine, engine.FormatStatementAt(doc.Text, doc.Lines.ToOffset(p.Position)), explicitRequest: true);
        }

        // ------------------------------------------------------------------ result handling

        private LspTextEdit[] Complete(TextDocument doc, QuillEngine engine, FormatResult result, bool explicitRequest)
        {
            var edits = ToLspEdits(doc, result.Edit, out var invalidEdit);
            if (invalidEdit != null)
            {
                _log.Error(invalidEdit);
                _client.Status("Formatter produced an invalid edit; the document was not changed", false);
                return NoEdits;
            }

            if (explicitRequest || result.Changed || !result.Success) Report(doc, engine, result, explicitRequest);
            return edits;
        }

        private void Report(TextDocument doc, QuillEngine engine, FormatResult result, bool logDiagnostics)
        {
            var message = !string.IsNullOrEmpty(result.Message) ? result.Message : result.Changed ? "Formatted" : "Already formatted";
            _client.Status(message, result.Success);

            bool logSyntaxErrors = logDiagnostics && engine.Settings.Formatting.ReportSyntaxErrors && result.Diagnostics.Count > 0;
            // A failure caused by syntax errors is described by the diagnostics below; log anything else here.
            if (!result.Success && !logSyntaxErrors) _client.Log(MessageType.Error, $"{DisplayName(doc.Uri)}: {message}");
            if (!logSyntaxErrors) return;
            foreach (var d in result.Diagnostics)
                _client.Log(MessageType.Warning, $"{DisplayName(doc.Uri)}({d.Line},{d.Column}): {d.Message}");
        }

        /// <summary>Converts the single Core edit (offsets) to LSP (line/UTF-16 character).</summary>
        private static LspTextEdit[] ToLspEdits(TextDocument doc, TextEdit? edit, out string invalidEdit)
        {
            invalidEdit = null;
            if (!edit.HasValue) return NoEdits;

            var e = edit.Value;
            if (e.Start < 0 || e.Length < 0 || e.End > doc.Text.Length)
            {
                invalidEdit = $"Ignoring an edit outside the document: {e} (document length {doc.Text.Length})";
                return NoEdits;
            }
            return new[] { doc.Lines.ToEdit(e.Start, e.End, e.NewText) };
        }

        private static string DisplayName(string uri) =>
            Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile ? parsed.LocalPath : uri;
    }
}

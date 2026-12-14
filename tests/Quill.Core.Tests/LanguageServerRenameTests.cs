using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Quill.LanguageServer;
using Quill.LanguageServer.Documents;
using Quill.LanguageServer.Handlers;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>The language server's rename (F2) for table aliases: prepareRename, rename, refusals, CRLF documents.</summary>
    public sealed class LanguageServerRenameTests : IDisposable
    {
        private const string Uri = "file:///c%3A/temp/rename.sql";

        private readonly string _settingsDir;
        private readonly Logger _log = new Logger(TextWriter.Null, verbose: false);
        private readonly EngineHost _engine;
        private readonly DocumentStore _documents = new DocumentStore();
        private readonly RenameHandlers _handlers;
        private int _version;

        public LanguageServerRenameTests()
        {
            _settingsDir = Path.Combine(Path.GetTempPath(), "quill-ls-rename-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_settingsDir);
            _engine = new EngineHost(_log);
            _engine.Start(_settingsDir);
            _handlers = new RenameHandlers(_documents, _engine, _log);
        }

        public void Dispose()
        {
            _engine.Dispose();
            try
            {
                Directory.Delete(_settingsDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>Opens the text (without its '|') and returns the caret's position.</summary>
        private (string text, Position position) Open(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            string text = textWithCaret.Remove(caret, 1);
            _documents.Open(new TextDocumentItem { Uri = Uri, LanguageId = "sql", Version = ++_version, Text = text });
            return (text, new LineIndex(text).ToPosition(caret));
        }

        private static string Apply(string text, IEnumerable<LspTextEdit> edits)
        {
            var lines = new LineIndex(text);
            var sb = new StringBuilder();
            int at = 0;
            foreach (var e in edits.Select(e => (start: lines.ToOffset(e.Range.Start), end: lines.ToOffset(e.Range.End), e.NewText)).OrderBy(e => e.start))
            {
                sb.Append(text, at, e.start - at).Append(e.NewText);
                at = e.end;
            }
            return sb.Append(text, at, text.Length - at).ToString();
        }

        [Fact]
        public void Capability_AsksForPrepare()
        {
            var caps = new ServerCapabilities();
            _handlers.AddCapabilities(caps);
            Assert.True(caps.RenameProvider.PrepareProvider);
            var json = JsonSerializer.Serialize(caps, RpcJson.Options);
            Assert.Contains("\"renameProvider\":{\"prepareProvider\":true}", json);
        }

        [Fact]
        public void Prepare_OnAReference_GivesThatTokenAndTheName()
        {
            var (text, position) = Open("select c.Name\r\nfrom Customer [c]\r\nwhere [c|].Id = 1");
            var r = _handlers.Prepare(new PrepareRenameParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position });
            Assert.Equal("c", r.Placeholder);
            Assert.Equal(2, r.Range.Start.Line);
            Assert.Equal(6, r.Range.Start.Character);
            Assert.Equal(9, r.Range.End.Character);
        }

        [Fact]
        public void Rename_EditsEveryReference_OnCrlfText()
        {
            var (text, position) = Open("select c.Name,\r\n  [c].Id\r\nfrom Customer c|\r\nwhere c.Id = 1;\r\nselect c.Id from Contact c");
            var edit = _handlers.Rename(new RenameParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position, NewName = "cu" });
            var edits = edit.Changes[Uri];
            Assert.Equal(4, edits.Length);
            Assert.Equal("select cu.Name,\r\n  [cu].Id\r\nfrom Customer cu\r\nwhere cu.Id = 1;\r\nselect c.Id from Contact c", Apply(text, edits));
            // The uri key is written as it is.
            Assert.Contains("\"" + Uri + "\"", JsonSerializer.Serialize(edit, RpcJson.Options));
        }

        [Fact]
        public void Rename_TakenName_IsAnErrorWithTheReason()
        {
            var (_, position) = Open("select c.Name, i.Amount from Customer c| join Invoice i on i.CustomerId = c.Id");
            var ex = Assert.Throws<RpcException>(() =>
                _handlers.Rename(new RenameParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position, NewName = "i" }));
            Assert.Contains("already used", ex.Message);
        }

        [Fact]
        public void NotAnAlias_IsAnError()
        {
            var (_, position) = Open("select c.Name from Cust|omer c");
            Assert.Throws<RpcException>(() => _handlers.Prepare(new PrepareRenameParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position }));
        }
    }
}

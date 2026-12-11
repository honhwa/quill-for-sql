using Quill.LanguageServer.Documents;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Handlers
{
    /// <summary>didOpen / didChange (full text) / didClose.</summary>
    internal sealed class TextSyncHandlers : ILspFeature
    {
        private readonly DocumentStore _documents;
        private readonly Logger _log;

        public TextSyncHandlers(DocumentStore documents, Logger log)
        {
            _documents = documents;
            _log = log;
        }

        public void Register(LspServer server)
        {
            server.OnNotification<DidOpenTextDocumentParams>(Methods.DidOpen, DidOpen);
            server.OnNotification<DidChangeTextDocumentParams>(Methods.DidChange, DidChange);
            server.OnNotification<DidCloseTextDocumentParams>(Methods.DidClose, DidClose);
        }

        public void AddCapabilities(ServerCapabilities capabilities)
        {
            capabilities.TextDocumentSync = new TextDocumentSyncOptions { OpenClose = true, Change = TextDocumentSyncKind.Full };
        }

        private void DidOpen(DidOpenTextDocumentParams p)
        {
            if (p.TextDocument?.Uri == null) return;
            _documents.Open(p.TextDocument);
            _log.Trace($"Opened {p.TextDocument.Uri} ({_documents.Count} open)");
        }

        private void DidChange(DidChangeTextDocumentParams p)
        {
            if (p.TextDocument?.Uri == null) return;
            if (!_documents.Change(p.TextDocument, p.ContentChanges))
                _log.Warn("didChange for a document that is not open: " + p.TextDocument.Uri);
        }

        private void DidClose(DidCloseTextDocumentParams p)
        {
            if (p.TextDocument?.Uri == null) return;
            _documents.Close(p.TextDocument.Uri);
            _log.Trace($"Closed {p.TextDocument.Uri} ({_documents.Count} open)");
        }
    }
}

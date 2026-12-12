using System;
using System.Collections.Generic;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Documents
{
    /// <summary>
    /// Text of the documents the client has open. Only touched from the dispatcher thread, so it needs
    /// no locking.
    /// </summary>
    internal sealed class DocumentStore
    {
        private readonly Dictionary<string, TextDocument> _documents = new Dictionary<string, TextDocument>(StringComparer.Ordinal);

        public int Count => _documents.Count;

        public void Open(TextDocumentItem item)
        {
            _documents[item.Uri] = new TextDocument(item.Uri, item.LanguageId, item.Version, item.Text);
        }

        /// <summary>
        /// Applies didChange content changes in order. The server asks for full sync, but ranged
        /// changes are handled too in case a client sends them anyway.
        /// </summary>
        public bool Change(VersionedTextDocumentIdentifier id, IReadOnlyList<TextDocumentContentChangeEvent> changes)
        {
            if (!_documents.TryGetValue(id.Uri, out var doc)) return false;
            var text = doc.Text;
            if (changes != null)
            {
                foreach (var change in changes)
                {
                    if (change?.Range == null)
                    {
                        text = change?.Text ?? "";
                        continue;
                    }
                    var lines = new LineIndex(text);
                    int start = lines.ToOffset(change.Range.Start);
                    int end = Math.Max(start, lines.ToOffset(change.Range.End));
                    text = text.Substring(0, start) + (change.Text ?? "") + text.Substring(end);
                }
            }
            _documents[id.Uri] = doc.WithText(id.Version ?? doc.Version + 1, text);
            return true;
        }

        public void Close(string uri) => _documents.Remove(uri);

        /// <summary>The open document, or null.</summary>
        public TextDocument TryGet(string uri) => uri != null && _documents.TryGetValue(uri, out var doc) ? doc : null;

        /// <summary>The open document, or a RequestFailed error for the client.</summary>
        public TextDocument Get(TextDocumentIdentifier id)
        {
            if (id?.Uri == null) throw RpcException.InvalidParams("textDocument.uri is required");
            if (_documents.TryGetValue(id.Uri, out var doc)) return doc;
            throw RpcException.RequestFailed("Document is not open: " + id.Uri);
        }
    }
}

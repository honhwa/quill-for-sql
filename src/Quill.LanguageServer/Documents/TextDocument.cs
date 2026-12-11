namespace Quill.LanguageServer.Documents
{
    /// <summary>An open document. Immutable: a change produces a new instance.</summary>
    internal sealed class TextDocument
    {
        private LineIndex _lines;

        public TextDocument(string uri, string languageId, int version, string text)
        {
            Uri = uri;
            LanguageId = languageId;
            Version = version;
            Text = text ?? "";
        }

        public string Uri { get; }
        public string LanguageId { get; }
        public int Version { get; }
        public string Text { get; }

        /// <summary>Built on first use and cached for this version of the text.</summary>
        public LineIndex Lines => _lines ??= new LineIndex(Text);

        public TextDocument WithText(int version, string text) => new TextDocument(Uri, LanguageId, version, text);
    }
}

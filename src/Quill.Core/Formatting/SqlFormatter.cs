using Quill.Core.Settings;

namespace Quill.Core.Formatting
{
    // Placeholder so hosts can build against the API; replaced by the real formatter.
    internal sealed class SqlFormatter
    {
        public SqlFormatter(FormatProfile profile, FormattingSettings settings) { }
        public FormatResult FormatDocument(string text) => FormatResult.Unchanged("Formatter not implemented yet");
        public FormatResult FormatRange(string text, int start, int end, bool quiet = false) => FormatResult.Unchanged("Formatter not implemented yet");
        public TextSpan? FindStatementAt(string text, int offset) => null;
    }
}

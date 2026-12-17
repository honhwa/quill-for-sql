using System;
using Quill.Core.Completion;

namespace Quill.Ssms.Features.Search
{
    /// <summary>Quill > Find in Database: opens the search with the selected text, or the name at the caret.</summary>
    internal static class SearchCommands
    {
        private const int MaxSeed = 128;

        public static void Open()
        {
            try
            {
                QuillHost.EnsureInitialized();
                SearchWindow.ShowOrActivate(Seed());
            }
            catch (Exception ex)
            {
                Log.Error("Find in Database window", ex);
                QuillHost.SetStatus("Quill: could not open Find in Database - " + ex.Message);
            }
        }

        /// <summary>The selection (one line), or the name the caret is in or next to (not a keyword); null for none.</summary>
        private static string Seed()
        {
            try
            {
                var view = QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView;
                if (view == null) return null;
                if (!view.Selection.IsEmpty)
                {
                    string selected = view.Selection.SelectedSpans[0].GetText().Trim();
                    return selected.Length == 0 || selected.Length > MaxSeed || selected.IndexOfAny(new[] { '\r', '\n' }) >= 0 ? null : selected;
                }
                var caret = view.Caret.Position.BufferPosition;
                var line = caret.GetContainingLine();
                string text = line.GetText();
                int at = caret.Position - line.Start.Position;
                int start = at, end = at;
                while (start > 0 && IsNameChar(text[start - 1])) start--;
                while (end < text.Length && IsNameChar(text[end])) end++;
                if (end - start < 2) return null;
                string word = text.Substring(start, end - start).TrimStart('@', '#');
                return word.Length < 2 || Identifiers.IsReserved(word) ? null : word;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("search-seed", "Find in Database: reading the word at the caret failed: " + ex.Message);
                return null;
            }
        }

        private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';
    }
}

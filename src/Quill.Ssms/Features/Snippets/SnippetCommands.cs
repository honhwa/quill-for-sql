using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core.Completion;

namespace Quill.Ssms.Features.Snippets
{
    /// <summary>
    /// Quill > Snippets... and New Snippet from Selection: both open Quill Settings on its Snippets page, which
    /// saves snippets.json; the settings watcher then rebuilds the engine (QuillHost.Reload), so the snippets
    /// show up in the next completion list.
    /// </summary>
    internal static class SnippetCommands
    {
        /// <summary>Opens the Snippets page of Quill Settings.</summary>
        public static void OpenSnippets() => SettingsWindow.Open("snippets");

        /// <summary>Whether the active query window has selected text (New Snippet from Selection is enabled).</summary>
        public static bool HasSelection()
        {
            try
            {
                var view = ActiveView();
                return view != null && !view.Selection.IsEmpty;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Opens the Snippets page with a new snippet whose body is the selection: from the start of its first line
        /// when only spaces come before it there, so the lines keep their indents relative to each other.
        /// </summary>
        public static void NewFromSelection()
        {
            var view = ActiveView();
            if (view == null || view.Selection.IsEmpty)
            {
                QuillHost.SetStatus("Quill: select the SQL for the snippet first");
                return;
            }
            var spans = view.Selection.SelectedSpans;
            var first = spans[0];
            var line = first.Start.GetContainingLine();
            string before = first.Snapshot.GetText(line.Start, first.Start - line.Start);
            string text = (before.Trim().Length == 0 ? before : "") + string.Join("\n", spans.Select(s => s.GetText()));

            var profile = QuillHost.Engine.Profile.Text;
            string body = SnippetBody.FromText(text, profile.TabSize, profile.IndentSize);
            if (body.Length == 0)
            {
                QuillHost.SetStatus("Quill: the selection is empty");
                return;
            }

            // QuillSettings.exe deletes it once read (it is in the temp folder).
            string folder = Path.Combine(Path.GetTempPath(), "Quill");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "new-snippet-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(path, body, new UTF8Encoding(false));
            SettingsWindow.Open("snippets", path);
        }

        private static IWpfTextView ActiveView() => QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView;
    }
}

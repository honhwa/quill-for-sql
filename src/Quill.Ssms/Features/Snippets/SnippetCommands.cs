using System.IO;

namespace Quill.Ssms.Features.Snippets
{
    /// <summary>Quill > Edit Snippets: opens snippets.json (created from the built-in set the first time).</summary>
    internal static class SnippetCommands
    {
        /// <summary>
        /// Opens snippets.json in an editor window. Saving it raises the settings watcher, which rebuilds the engine
        /// (QuillHost.Reload), so edited snippets show up in the next completion list.
        /// </summary>
        public static void OpenSnippets()
        {
            var store = QuillHost.Store;
            bool existed = File.Exists(store.SnippetsPath);
            string path = store.EnsureSnippetsFile();
            if (!existed) Log.Write("Created " + path + " with the built-in snippets");
            QuillPackage.OpenDocument(path);
            QuillHost.SetStatus($"Quill: {QuillHost.Engine.Snippets.Count} snippets; saving the file reloads them");
        }
    }
}

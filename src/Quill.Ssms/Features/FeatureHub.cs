using System;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;

namespace Quill.Ssms.Features
{
    /// <summary>
    /// Where the editor features start. QuillPackage is only loaded when a Quill menu command runs, so
    /// anything that must run from the start hangs off the MEF text view listener instead:
    /// - <see cref="StartGlobal"/> runs once, when the first SQL editor opens;
    /// - <see cref="AttachView"/> runs for every SQL editor, after Quill's command filter is in its chain.
    /// Each feature is isolated: one that throws is logged and the others still start.
    /// </summary>
    internal static class FeatureHub
    {
        private static bool _started;

        public static void StartGlobal()
        {
            if (_started) return;
            _started = true;
            Run("execution monitor", Execution.ExecutionFeature.Start);
            Run("IntelliSense refresh link", CodeCompletion.LocalCacheLink.TryHook);
            Run("execution history", History.HistoryFeature.Start);
            Run("window captions and tab colors", Chrome.ChromeFeature.Start);
            Run("result grid", ResultGrid.ResultGridFeature.Start);
            Run("Object Explorer dark tree", ObjectExplorer.DarkTreeFeature.Start);
            Run("open a query window on connect", ObjectExplorer.OpenQueryOnConnect.Start);
            Run("my servers", ObjectExplorer.MyServers.Start);
            Run("SSMS 17-style shortcuts", SsmsShortcuts.Run);
            Run("update checks", Updates.UpdateFeature.Start);
        }

        public static void AttachView(IWpfTextView view, IVsTextView adapter, string file, SqlCommandFilter filter)
        {
            Run("turn off SSMS's own lists", () => SsmsListsOff.Run(adapter));
            // First: it only takes Tab / Shift+Tab while a snippet's placeholders are active.
            Run("snippets", () => Snippets.SnippetSession.Attach(view, filter));
            // Before keyword case: it takes Tab only while its hint shows, and then nothing else should see that Tab.
            Run("alias rename hint", () => Refactor.AliasRenameHint.Attach(view, filter));
            Run("parameter info", () => SignatureHelp.SignatureHelpFeature.Attach(view, filter));
            Run("hover details", () => CodeCompletion.SsmsTipGate.Attach(view));
            Run("keyword case while typing", () => TypingCase.TypingCaseFeature.Attach(view, filter));
            Run("execution monitor (view)", () => Execution.ExecutionFeature.AttachView(view, adapter, file, filter));
            if (!CodeCompletion.LocalCacheLink.Active) Run("IntelliSense refresh link (view)", CodeCompletion.LocalCacheLink.TryHook);
            Run("window captions and tab colors (view)", () => Chrome.ChromeFeature.AttachView(view, adapter, file));
            Run("vim surround (VsVim)", () => Vim.VsVimSurround.Attach(view));
            Run("vim change list (VsVim)", () => Vim.VsVimChangeList.Attach(view));
        }

        private static void Run(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error("feature start: " + name, ex);
            }
        }
    }
}

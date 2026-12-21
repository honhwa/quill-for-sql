using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Takes over SSMS's list of open windows (Tabs.ReplaceListButton): the shell's "Window.ShowEzMDIFileList"
    /// command (Ctrl+Alt+Down, and the list button at the end of the tabs) opens Quill's tab list instead, through
    /// a priority command target that sees the command before the shell does. In case the button does not go
    /// through the command (the shell's button opens its popup itself), the buttons of each tab well are also
    /// looked at once (and logged), and the window list button (PART_TabPopupButton) opens Quill's list on click.
    /// </summary>
    internal static class TabListButton
    {
        /// <summary>stdidcmd.h cmdidShowEzMDIFileMenu, in the standard command set (guidVSStd97).</summary>
        private const uint ShowEzMdiFileMenu = 1643;
        /// <summary>stdidcmd.h cmdidExit (File > Exit): watched, not handled, for ExitWithoutSaving.</summary>
        private const uint Exit = 229;
        private static readonly Guid Std97 = new Guid("5EFC7975-14BC-11CF-9B2B-00AA00573819");
        /// <summary>SSMS 21 and 22's own Rename Tab (guidSqlStudioCmdSet, cmdidRenameTab).</summary>
        private static readonly Guid SsmsCmdSet = new Guid("58C44258-38C9-4CA5-AD05-50C0C47FCB78");
        private const uint SsmsRenameTab = 594;
        /// <summary>
        /// Names that mark the window list button. The shell's is PART_TabPopupButton, a DropDownButton in the
        /// DocumentGroupControl template (Microsoft.VisualStudio.Shell.ViewManager in SSMS 19 and 22).
        /// </summary>
        private static readonly string[] ListButtonWords = { "PART_TabPopupButton", "WindowList", "DocumentList", "FileList", "TabList", "EzMDI" };
        private static readonly ConditionalWeakTable<object, object> SeenWells = new ConditionalWeakTable<object, object>();
        private static readonly HashSet<string> Logged = new HashSet<string>();
        private static uint _cookie;
        private static bool _registered;

        private static bool Enabled => TabsFeature.Settings.ReplaceListButton;

        /// <summary>Registers the command target once (any thread with shell services; called on the UI thread).</summary>
        public static void Register()
        {
            if (_registered) return;
            _registered = true;
            try
            {
                var register = QuillHost.Services?.Get<IVsRegisterPriorityCommandTarget>(typeof(SVsRegisterPriorityCommandTarget));
                if (register == null)
                {
                    _registered = false; // the package's services may come later
                    return;
                }
                int hr = register.RegisterPriorityCommandTarget(0, new Target(), out _cookie);
                Log.Write(hr >= 0
                    ? "Tabs: watching the window list command (Ctrl+Alt+Down, the list button)"
                    : $"Tabs: could not watch the window list command (0x{hr:X8}); Quill > Tabs still opens the list");
            }
            catch (Exception ex)
            {
                Log.Error("Tabs: registering the window list command target", ex);
            }
        }

        private sealed class Target : IOleCommandTarget
        {
            public int QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText) =>
                HResult.OLECMDERR_E_NOTSUPPORTED;

            public int Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
            {
                // Close All and the like: untitled windows marked saved before the shell asks about them all.
                if (CloseWithoutSaving.IsCloseCommand(pguidCmdGroup, nCmdID) && !OleCmdExecOpt.IsQueryParameterList(nCmdexecopt))
                {
                    var group = pguidCmdGroup;
                    ChromeGuard.Run("close without asking to save", () => CloseWithoutSaving.BeforeCommand(group, nCmdID));
                    return HResult.OLECMDERR_E_NOTSUPPORTED; // the shell closes the windows as usual
                }
                // Ctrl+Tab, Ctrl+Shift+Tab: Quill's list as the window switcher (SSMS's own when it can't).
                if ((nCmdID == TabSwitcher.NextDocumentNav || nCmdID == TabSwitcher.PrevDocumentNav) && pguidCmdGroup == Std97
                    && TabsFeature.Settings.CtrlTabSwitcher && !OleCmdExecOpt.IsQueryParameterList(nCmdexecopt))
                {
                    return TabListWindow.ShowSwitcher(nCmdID == TabSwitcher.PrevDocumentNav) ? HResult.S_OK : HResult.OLECMDERR_E_NOTSUPPORTED;
                }
                // SSMS's Rename Tab sets the caption, which Quill's name would cover, and cannot go back to the
                // automatic name: Quill's rename instead (kept with the window, empty for the automatic name).
                if (nCmdID == SsmsRenameTab && pguidCmdGroup == SsmsCmdSet && !OleCmdExecOpt.IsQueryParameterList(nCmdexecopt))
                {
                    var state = TabsFeature.ContextState();
                    if (state == null) return HResult.OLECMDERR_E_NOTSUPPORTED;
                    TabsFeature.AskRename(state);
                    return HResult.S_OK;
                }
                if (nCmdID == Exit && pguidCmdGroup == Std97 && !OleCmdExecOpt.IsQueryParameterList(nCmdexecopt))
                {
                    ChromeGuard.Run("close without asking to save", ExitWithoutSaving.Prepare);
                    return HResult.OLECMDERR_E_NOTSUPPORTED; // the shell exits as usual
                }
                if (nCmdID != ShowEzMdiFileMenu || pguidCmdGroup != Std97 || !Enabled) return HResult.OLECMDERR_E_NOTSUPPORTED;
                if (OleCmdExecOpt.IsQueryParameterList(nCmdexecopt)) return HResult.OLECMDERR_E_NOTSUPPORTED;
                TabListWindow.ShowOrActivate();
                return HResult.S_OK;
            }
        }

        // ---------------------------------------------------------------- the button itself

        /// <summary>Looks at the buttons of the tab well <paramref name="tab"/> is in (once per well).</summary>
        public static void Hook(FrameworkElement tab)
        {
            if (tab == null) return;
            Register();
            var well = Well(tab);
            if (well == null || SeenWells.TryGetValue(well, out _)) return;
            SeenWells.Add(well, true);
            foreach (var button in Descendants(well).OfType<ButtonBase>())
            {
                if (InsideTab(button, well)) continue;
                string about = Describe(button);
                bool isList = ListButtonWords.Any(w => about.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
                lock (Logged)
                {
                    if (Logged.Add(about)) Log.Write("Tabs: tab well button " + about + (isList ? " - the window list button" : ""));
                }
                if (!isList) continue;
                button.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    if (!Enabled) return;
                    e.Handled = true;
                    TabListWindow.ShowOrActivate();
                };
            }
        }

        /// <summary>The tab's well: the first ancestor that is a document group control.</summary>
        private static DependencyObject Well(DependencyObject tab)
        {
            for (var d = VisualTreeHelper.GetParent(tab); d != null; d = Parent(d))
            {
                var name = d.GetType().Name;
                if (name.IndexOf("DocumentGroupControl", StringComparison.Ordinal) >= 0 || name.IndexOf("TabGroupControl", StringComparison.Ordinal) >= 0)
                    return d;
            }
            return null;
        }

        private static bool InsideTab(DependencyObject d, DependencyObject well)
        {
            for (; d != null && !ReferenceEquals(d, well); d = Parent(d))
                if (d.GetType().Name.IndexOf("TabItem", StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static DependencyObject Parent(DependencyObject d) =>
            d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            int seen = 0;
            while (stack.Count > 0 && seen++ < 5000)
            {
                var d = stack.Pop();
                int n = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(d) : 0;
                for (int i = 0; i < n; i++)
                {
                    var child = VisualTreeHelper.GetChild(d, i);
                    yield return child;
                    stack.Push(child);
                }
            }
        }

        /// <summary>Type, name, automation id and name, tooltip and command of a button, for matching and the log.</summary>
        private static string Describe(ButtonBase b)
        {
            var parts = new List<string> { b.GetType().FullName };
            void Add(string label, object value)
            {
                var text = value as string ?? (value as RoutedCommand)?.Name ?? value?.GetType().Name;
                if (!string.IsNullOrEmpty(text)) parts.Add(label + "=" + text);
            }
            Add("name", b.Name);
            Add("automationId", AutomationProperties.GetAutomationId(b));
            Add("automationName", AutomationProperties.GetName(b));
            Add("tooltip", b.ToolTip is ToolTip t ? t.Content : b.ToolTip);
            Add("command", b.Command);
            if (b.CommandParameter != null) Add("parameter", b.CommandParameter.ToString());
            return string.Join(" ", parts);
        }
    }
}

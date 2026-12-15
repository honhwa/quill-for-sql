using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Ssms.Features.Chrome;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// What Ctrl+Tab (Quill's tab list as a window switcher, <see cref="TabListWindow.ShowSwitcher"/>) needs from the
    /// shell: the document windows in the order of their tabs, the order they were last active in, the active one,
    /// and whether Ctrl is still held.
    /// </summary>
    internal static class TabSwitcher
    {
        /// <summary>stdidcmd.h cmdidNextDocumentNav / cmdidPrevDocumentNav (Window.NextDocumentWindowNav, Ctrl+Tab), in guidVSStd97.</summary>
        public const uint NextDocumentNav = 1124;
        public const uint PrevDocumentNav = 1125;
        private const int VK_CONTROL = 0x11;
        private const int MaxRecent = 500;

        /// <summary>The frames' views (WindowFrame.FrameView), last active first.</summary>
        private static readonly List<object> Recent = new List<object>();
        private static IVsMonitorSelection _selection;
        private static SelectionEvents _sink;

        /// <summary>Starts noting which document window is active, for the most recently used order (once).</summary>
        public static void Start()
        {
            if (_selection != null) return;
            var selection = QuillHost.Services?.Get<IVsMonitorSelection>(typeof(SVsShellMonitorSelection));
            if (selection == null) return;
            _sink = new SelectionEvents(Note);
            if (selection.AdviseSelectionEvents(_sink, out uint _) < 0) return;
            _selection = selection;
            Note();
        }

        public static bool CtrlDown() => (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

        public static IVsWindowFrame ActiveFrame()
        {
            var selection = _selection ?? QuillHost.Services?.Get<IVsMonitorSelection>(typeof(SVsShellMonitorSelection));
            return selection != null && selection.GetCurrentElementValue(SelectionEvents.DocumentFrame, out object value) >= 0 ? value as IVsWindowFrame : null;
        }

        /// <summary>The object that stands for a frame: its view (the tab's DataContext), else the frame.</summary>
        public static object Key(IVsWindowFrame frame) => frame == null ? null : FrameProps.FrameView(frame) ?? frame;

        private static void Note()
        {
            var key = Key(ActiveFrame());
            if (key == null) return;
            Recent.RemoveAll(k => ReferenceEquals(k, key));
            Recent.Insert(0, key);
            if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        }

        /// <summary>Where a frame is in the most recently used order; int.MaxValue when it was never active.</summary>
        public static int RecentRank(IVsWindowFrame frame)
        {
            var key = Key(frame);
            int i = key == null ? -1 : Recent.FindIndex(k => ReferenceEquals(k, key));
            return i < 0 ? int.MaxValue : i;
        }

        /// <summary>
        /// The document windows' views in the order of their tabs: each tab group's tabs left to right, groups in the
        /// order of the window layout. From the shell's window model (Microsoft.VisualStudio.PlatformUI.Shell:
        /// ViewManager.Instance.WindowProfile, whose DocumentGroups hold their Views in tab order). Empty when the
        /// model cannot be read.
        /// </summary>
        public static List<object> ViewsInTabOrder()
        {
            var list = new List<object>();
            try
            {
                Type manager = null;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    manager = assembly.GetType("Microsoft.VisualStudio.PlatformUI.Shell.ViewManager", false);
                    if (manager != null) break;
                }
                var instance = manager?.GetProperty("Instance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null);
                var profile = instance?.GetType().GetProperty("WindowProfile")?.GetValue(instance);
                Walk(profile, false, list, 0);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("tabs-taborder", "Tabs: could not read the order of the tabs (" + ex.Message + "); Ctrl+Tab goes by when windows were last active");
            }
            return list;
        }

        private static void Walk(object element, bool inDocuments, List<object> list, int depth)
        {
            if (element == null || depth > 40) return;
            if (Is(element.GetType(), "DocumentGroup")) inDocuments = true;
            else if (inDocuments && Is(element.GetType(), "View"))
            {
                list.Add(element);
                return;
            }
            if (element.GetType().GetProperty("Children")?.GetValue(element) is IEnumerable children)
                foreach (var child in children) Walk(child, inDocuments, list, depth + 1);
        }

        private static bool Is(Type type, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (t.Name == name && t.Namespace == "Microsoft.VisualStudio.PlatformUI.Shell") return true;
            return false;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
    }
}

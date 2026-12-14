using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;

namespace Quill.Ssms.Features.ObjectExplorer
{
    /// <summary>
    /// Object Explorer's tree is a WinForms TreeView drawn without a visual style: light [+]/[-] boxes, and a
    /// light gray selection whenever the pane does not have focus, even in a dark theme. With a dark tree
    /// background this gives it Windows' own dark tree style ("DarkMode_Explorer"): arrows, and a dark
    /// selection in both states. Off with objectExplorer.darkTree = false.
    ///
    /// The tree exists before (and is recreated after) anything Quill can hook, so the UI thread's windows
    /// are scanned for it: every 2 seconds until it is found, then every 10 to catch a reopened pane.
    /// </summary>
    internal static class DarkTreeFeature
    {
        private const string DarkTheme = "DarkMode_Explorer";

        private static DispatcherTimer _timer;
        private static readonly HashSet<TreeView> Styled = new HashSet<TreeView>();
        /// <summary>Trees given the dark style, so a switch to a light theme can undo it.</summary>
        private static readonly HashSet<TreeView> Darkened = new HashSet<TreeView>();
        private static bool _loggedFirst;

        public static void Start()
        {
            if (!QuillHost.Engine.Settings.ObjectExplorer.DarkTree) return;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (s, e) => Scan();
            _timer.Start();
            Scan();
        }

        private static void Scan()
        {
            try
            {
                foreach (var tree in FindTrees())
                {
                    if (Styled.Contains(tree)) continue;
                    Styled.Add(tree);
                    tree.HandleCreated += (s, e) => Apply(tree);
                    tree.Disposed += (s, e) =>
                    {
                        Styled.Remove(tree);
                        Darkened.Remove(tree);
                    };
                    tree.BackColorChanged += (s, e) => Apply(tree);
                    Apply(tree);
                    _timer.Interval = TimeSpan.FromSeconds(10);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Object Explorer dark tree", ex);
                _timer?.Stop();
            }
        }

        private static void Apply(TreeView tree)
        {
            try
            {
                if (!tree.IsHandleCreated) return;
                bool dark = tree.BackColor.GetBrightness() < 0.4f;
                if (!_loggedFirst)
                {
                    _loggedFirst = true;
                    Log.Write($"Object Explorer tree: {tree.GetType().FullName}, back {tree.BackColor}, draw mode {tree.DrawMode}, " +
                             $"hide selection {tree.HideSelection}, lines {tree.ShowLines}, {(dark ? "dark: applying " + DarkTheme : "light: left alone")}");
                }
                // A light theme keeps SSMS's own look; a tree that was made dark gets the light Explorer style back.
                if (dark)
                {
                    SetWindowTheme(tree.Handle, DarkTheme, null);
                    Darkened.Add(tree);
                }
                else if (Darkened.Remove(tree)) SetWindowTheme(tree.Handle, "Explorer", null);
                else return;
                tree.Invalidate();
            }
            catch (Exception ex)
            {
                Log.Error("Object Explorer dark tree (apply)", ex);
            }
        }

        /// <summary>Object Explorer's trees: TreeViews on this thread inside a control whose type is Object Explorer's.</summary>
        internal static List<TreeView> FindTrees()
        {
            var found = new List<TreeView>();
            var className = new StringBuilder(256);
            EnumThreadWindows(GetCurrentThreadId(), (top, _) =>
            {
                EnumChildWindows(top, (hwnd, __) =>
                {
                    className.Clear();
                    GetClassName(hwnd, className, className.Capacity);
                    if (className.ToString().IndexOf("SysTreeView32", StringComparison.OrdinalIgnoreCase) < 0) return true;
                    if (Control.FromHandle(hwnd) is TreeView tree && IsObjectExplorer(tree)) found.Add(tree);
                    return true;
                }, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static bool IsObjectExplorer(Control c)
        {
            for (int depth = 0; c != null && depth < 12; depth++, c = c.Parent)
                if ((c.GetType().FullName ?? "").IndexOf("ObjectExplorer", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);
    }
}

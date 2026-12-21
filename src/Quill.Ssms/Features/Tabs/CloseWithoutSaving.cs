using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Features.Execution;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Tabs > "Close query windows without asking to save". Closing one window (its X, a middle-click, Ctrl+F4,
    /// File > Close) tells the frame's listeners before the shell asks to save it: there, an untitled window with
    /// unsaved SQL has its text written to the tab store and its document marked saved, so the shell closes it
    /// without asking and the tab list (Ctrl+Shift+T) has it like any closed window.
    /// Close All, Close All But This, Close All But Pinned and Close Tabs to the Right ask about every window at once,
    /// before closing any: their commands are seen first (TabListButton's priority command target), and the untitled
    /// windows they may close are marked saved the same way.
    /// A window with a file of its own still asks (the changes belong in the file), and so does one whose text is not
    /// kept (too big). Windows marked saved that are still open once SSMS is usable again (Cancel in the prompt for a
    /// window with a file, a pinned window) are marked unsaved again.
    /// </summary>
    internal static class CloseWithoutSaving
    {
        private static readonly Guid Std97 = new Guid("5EFC7975-14BC-11CF-9B2B-00AA00573819");
        private static readonly Guid Std2K = new Guid("1496A755-94DE-11D0-8C3F-00C04FC2AAE2");
        private static readonly Guid Std11 = new Guid("D63DB1F0-404E-4B21-9648-CA8D99245EC3");
        private static readonly Guid Std15 = new Guid("712C6C80-883B-4AAD-B430-BBCA5256FA9D");
        private static readonly Guid Std18 = new Guid("638DE876-EB38-48F0-A64F-D08B7938A9E8");
        /// <summary>Window > Close All Documents (guidVSStd97).</summary>
        private const uint CloseAllDocuments = 627;
        /// <summary>Close All But This (guidVSStd2K).</summary>
        private const uint CloseAllButThis = 1650;
        /// <summary>Close All But Pinned (guidVSStd11).</summary>
        private const uint CloseAllButPinned = 22;
        /// <summary>Close All Tabs (guidVSStd15).</summary>
        private const uint CloseAllButToolWindows = 528;
        /// <summary>Close Tabs to the Right (guidVSStd18).</summary>
        private const uint CloseTabsToRight = 18;
        private const int UsableTicksBeforeUndo = 3;

        private static readonly List<TabState> Marked = new List<TabState>();
        private static DispatcherTimer _watch;
        private static int _usableTicks;

        private static bool Enabled
        {
            get
            {
                var s = TabsFeature.Settings;
                return s.SkipSavePromptOnClose && s.KeepText;
            }
        }

        /// <summary>A command that closes several windows after one "Save changes?" prompt for all of them.</summary>
        public static bool IsCloseCommand(Guid group, uint id) =>
            (id == CloseAllDocuments && group == Std97) || (id == CloseAllButToolWindows && group == Std15) || (id == CloseAllButPinned && group == Std11)
            || (id == CloseAllButThis && group == Std2K) || (id == CloseTabsToRight && group == Std18);

        /// <summary>Listens for <paramref name="window"/>'s frame closing (once its frame is known; UI thread).</summary>
        public static void Watch(QueryWindow window)
        {
            var frame = window.Frame;
            if (frame == null) return;
            var notify = new FrameNotify(window);
            int hr;
            if (Marshal.IsComObject(frame))
            {
                if (!(frame is IVsWindowFrame2 com))
                {
                    QuillHost.LogOnce("tabs-close-notify", "Tabs: a query window's frame has no IVsWindowFrame2; closing it asks to save as usual");
                    return;
                }
                hr = com.Advise(notify, out _);
            }
            else
            {
                // The shell's own IVsWindowFrame2, as the frame implements it (see DocDirtyState).
                var advise = frame.GetType().GetInterfaces().FirstOrDefault(i => i.Name == "IVsWindowFrame2")?.GetMethod("Advise");
                if (advise == null)
                {
                    QuillHost.LogOnce("tabs-close-notify", "Tabs: a query window's frame (" + frame.GetType().FullName + ") has no IVsWindowFrame2; closing it asks to save as usual");
                    return;
                }
                var args = new object[] { notify, 0u };
                hr = advise.Invoke(frame, args) is int r ? r : -1;
            }
            if (hr < 0) QuillHost.LogOnce("tabs-close-notify-hr", $"Tabs: listening for a query window closing failed (0x{hr:X8}); closing it asks to save as usual");
        }

        /// <summary>One of the close commands is about to run (before the shell's prompt): untitled windows are kept and marked saved.</summary>
        public static void BeforeCommand(Guid group, uint id)
        {
            if (!Enabled) return;
            // These two never close the active window.
            bool keepActive = (id == CloseAllButThis && group == Std2K) || (id == CloseTabsToRight && group == Std18);
            var active = keepActive ? ChromeFeature.ActiveQueryWindow() : null;
            var marked = TabsFeature.OpenStates().Where(s => !ReferenceEquals(s.Window, active)).Where(MarkSaved).ToList();
            if (marked.Count == 0) return;
            Log.Write($"Tabs: closing windows; {marked.Count} untitled window(s) kept and marked saved, so SSMS does not ask about them");
            Remember(marked);
        }

        /// <summary>The frame is closing and the shell has not asked to save yet (its view had its say first).</summary>
        private static void Closing(QueryWindow window)
        {
            if (!Enabled) return;
            var state = window.Tab;
            if (state == null || !MarkSaved(state)) return;
            Log.Write("Tabs: an untitled window is closing; kept and marked saved, so SSMS does not ask about it");
            Remember(new[] { state });
        }

        /// <summary>
        /// An untitled window with unsaved changes: its SQL written to the store (and waited for), then its document
        /// marked saved. False when it has a file, nothing unsaved, or its text could not be kept: SSMS asks as usual.
        /// </summary>
        private static bool MarkSaved(TabState state)
        {
            if (state.Closed || state.KeepAtExit || !TabsFeature.IsUntitled(state.Window)) return false;
            var doc = DocDirtyState.For(state);
            if (doc == null || doc.IsDirty() != true) return false;
            // Empty: nothing to ask about or to keep.
            if (state.Text().Trim().Length > 0 && !TabsFeature.KeepNow(state)) return false;
            return doc.SetDirty(false);
        }

        private static void Remember(IEnumerable<TabState> states)
        {
            foreach (var s in states)
                if (!Marked.Contains(s)) Marked.Add(s);
            if (_watch == null)
            {
                _watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
                _watch.Tick += (s, e) => ChromeGuard.Run("close without asking to save: check", Check);
            }
            _usableTicks = 0;
            _watch.Stop();
            _watch.Start();
        }

        /// <summary>
        /// A prompt for another window is modal and disables the main window: still deciding. Usable for a moment
        /// with a marked window still open: it stays, and is marked unsaved again.
        /// </summary>
        private static void Check()
        {
            var main = NativeMethods.MainWindow();
            if (main != IntPtr.Zero && !IsWindowEnabled(main))
            {
                _usableTicks = 0;
                return;
            }
            if (++_usableTicks < UsableTicksBeforeUndo) return;
            _watch.Stop();
            int n = 0;
            foreach (var state in Marked)
            {
                if (state.Closed || state.KeepAtExit) continue;
                if (DocDirtyState.For(state)?.SetDirty(true) == true) n++;
            }
            Marked.Clear();
            if (n > 0) Log.Write($"Tabs: {n} window(s) marked saved stayed open; marked unsaved again");
        }

        /// <summary>
        /// Told when the frame closes, before the shell asks to save (WindowFrame.QueryCloseFrame: the view's own
        /// OnClose first, then each listener's, then the document is released, asking when it is dirty).
        /// </summary>
        private sealed class FrameNotify : IVsWindowFrameNotify, IVsWindowFrameNotify2
        {
            private readonly WeakReference<QueryWindow> _window;

            public FrameNotify(QueryWindow window)
            {
                _window = new WeakReference<QueryWindow>(window);
            }

            public int OnShow(int fShow) => 0;
            public int OnMove() => 0;
            public int OnSize() => 0;
            public int OnDockableChange(int fDockable) => 0;

            public int OnClose(ref uint pgrfSaveOptions)
            {
                if (_window.TryGetTarget(out var window)) ChromeGuard.Run("close without asking to save", () => Closing(window));
                return 0;
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
    }
}

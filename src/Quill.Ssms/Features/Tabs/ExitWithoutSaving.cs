using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Tabs > "Close SSMS without asking to save query windows". When SSMS is about to close (its main window gets
    /// WM_CLOSE or SC_CLOSE, Windows is ending the session, or File > Exit runs: all before SSMS's "Save changes?"
    /// prompt), each untitled query window with unsaved SQL has its text written to the tab store and its document
    /// marked saved, so the prompt leaves it out. Its record stays open as it closes (TabsFeature.Closed), so the
    /// next start offers it back like a window of an SSMS that ended.
    /// A window with a file of its own still asks: reopening it opens the file, so the changes belong in the file.
    /// When SSMS does not close after all (Cancel in the prompt for another window), the windows are marked unsaved
    /// again once the main window has been usable for a few seconds.
    /// A window's document (its frame's DocData, the editor's text buffer) is a .NET object in every SSMS, so it is not
    /// an instance of Quill's own IVsPersistDocData2 declaration: <see cref="DocDirtyState"/> calls the shell's interface
    /// it does implement, by reflection (and Quill's declaration only for a COM object).
    /// </summary>
    internal static class ExitWithoutSaving
    {
        private const int WM_CLOSE = 0x0010;
        private const int WM_QUERYENDSESSION = 0x0011;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_CLOSE = 0xF060;
        private const int SecondsBeforeUndo = 5;

        private static bool _hooked;
        private static IntPtr _main;
        private static DispatcherTimer _watch;
        private static int _usableTicks;

        /// <summary>Hooks SSMS's main window, once (UI thread). Tried again with every new query window until it works.</summary>
        public static void Install()
        {
            if (_hooked) return;
            var main = Application.Current?.MainWindow;
            if (main == null || !(PresentationSource.FromVisual(main) is HwndSource source)) return;
            // Hooks run newest first, so this one sees the close before the shell's own handling of it.
            source.AddHook(Hook);
            _main = source.Handle;
            _hooked = true;
        }

        private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_CLOSE || msg == WM_QUERYENDSESSION || (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_CLOSE))
                ChromeGuard.Run("close without asking to save", Prepare);
            return IntPtr.Zero;
        }

        /// <summary>SSMS is about to close (or File > Exit ran): untitled windows are kept and marked saved.</summary>
        public static void Prepare()
        {
            var settings = TabsFeature.Settings;
            if (!settings.SkipSavePromptOnExit || !settings.KeepText) return;
            int kept = 0, empty = 0, unsaved = 0, noDoc = 0;
            foreach (var state in TabsFeature.OpenStates())
            {
                if (state.KeepAtExit || !TabsFeature.IsUntitled(state.Window)) continue;
                var doc = DocDirtyState.For(state);
                if (doc == null)
                {
                    noDoc++;
                    continue;
                }
                if (doc.IsDirty() != true) continue;
                unsaved++;
                if (state.Text().Trim().Length == 0)
                {
                    // Nothing in it worth a prompt or a place in the list.
                    if (doc.SetDirty(false)) empty++;
                    continue;
                }
                // Too big to keep, or not written: SSMS asks as usual.
                if (!TabsFeature.KeepNow(state)) continue;
                if (!doc.SetDirty(false)) continue;
                state.KeepAtExit = true;
                kept++;
            }
            if (unsaved + noDoc == 0) return;
            Log.Write($"Tabs: SSMS is closing; of {unsaved} untitled window(s) with changes, {kept} kept for next time and {empty} empty one(s) closed without asking to save"
                + (noDoc > 0 ? $"; {noDoc} window(s) without a document Quill could mark saved" : ""));
            if (kept + empty > 0) WatchForCancel();
        }

        /// <summary>SSMS stayed open: the kept windows are marked unsaved again, as they were.</summary>
        private static void Undo()
        {
            int n = 0;
            foreach (var state in TabsFeature.OpenStates())
            {
                if (!state.KeepAtExit) continue;
                state.KeepAtExit = false;
                if (DocDirtyState.For(state)?.SetDirty(true) == true) n++;
            }
            if (n > 0) Log.Write($"Tabs: SSMS did not close; {n} window(s) marked unsaved again");
        }

        /// <summary>
        /// A prompt for another window is modal and disables the main window: still deciding. Usable for a few
        /// seconds with the windows still open: SSMS is not closing.
        /// </summary>
        private static void WatchForCancel()
        {
            if (_watch == null)
            {
                _watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
                _watch.Tick += (s, e) =>
                {
                    if (_main != IntPtr.Zero && !IsWindowEnabled(_main))
                    {
                        _usableTicks = 0;
                        return;
                    }
                    if (++_usableTicks < SecondsBeforeUndo) return;
                    _watch.Stop();
                    ChromeGuard.Run("close without asking to save: undo", Undo);
                };
            }
            _usableTicks = 0;
            _watch.Stop();
            _watch.Start();
        }

        /// <summary>A window's document, to read and set its unsaved state (IVsPersistDocData2.IsDocDataDirty / SetDocDataDirty).</summary>
        private sealed class DocDirtyState
        {
            private readonly object _doc;
            private readonly IVsPersistDocData2 _com;
            private readonly MethodInfo _isDirty, _setDirty;

            private DocDirtyState(object doc, IVsPersistDocData2 com, MethodInfo isDirty, MethodInfo setDirty)
            {
                _doc = doc;
                _com = com;
                _isDirty = isDirty;
                _setDirty = setDirty;
            }

            public static DocDirtyState For(TabState state)
            {
                var frame = state.Window.Frame;
                var doc = frame == null ? null : FrameProps.Get(frame, FrameProps.DocData);
                if (doc == null) return null;
                if (Marshal.IsComObject(doc)) return doc is IVsPersistDocData2 com ? new DocDirtyState(doc, com, null, null) : null;
                // The shell's own IVsPersistDocData2 (Microsoft.VisualStudio.Shell.Interop.8.0), as the object implements it.
                var api = doc.GetType().GetInterfaces().FirstOrDefault(i => i.Name == "IVsPersistDocData2");
                var isDirty = api?.GetMethod("IsDocDataDirty");
                var setDirty = api?.GetMethod("SetDocDataDirty");
                if (isDirty == null || setDirty == null)
                {
                    QuillHost.LogOnce("tabs-docdata", "Tabs: a query window's document (" + doc.GetType().FullName + ") has no IVsPersistDocData2; SSMS will ask to save it");
                    return null;
                }
                return new DocDirtyState(doc, null, isDirty, setDirty);
            }

            public bool? IsDirty()
            {
                try
                {
                    if (_com != null) return _com.IsDocDataDirty(out int dirty) >= 0 ? dirty != 0 : (bool?)null;
                    var args = new object[] { 0 };
                    return _isDirty.Invoke(_doc, args) is int hr && hr >= 0 ? Convert.ToInt32(args[0]) != 0 : (bool?)null;
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("tabs-docdata-dirty", "Tabs: reading a query window's unsaved state: " + (ex.InnerException ?? ex).Message);
                    return null;
                }
            }

            public bool SetDirty(bool dirty)
            {
                try
                {
                    if (_com != null) return _com.SetDocDataDirty(dirty ? 1 : 0) >= 0;
                    return _setDirty.Invoke(_doc, new object[] { dirty ? 1 : 0 }) is int hr && hr >= 0;
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("tabs-docdata-set", "Tabs: marking a query window saved: " + (ex.InnerException ?? ex).Message);
                    return false;
                }
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
    }
}

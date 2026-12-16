using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Quill.Ssms.Features.ResultGrid
{
    /// <summary>
    /// The mouse's horizontal wheel (tilt or thumb wheel) scrolls the results grid sideways.
    ///
    /// SSMS's GridControl handles WM_MOUSEHWHEEL itself (SSMS 19 and 22: OnMouseWheelHorizontal, a column per
    /// step), but the message never gets to it: SSMS's message loop hands it to the shell first. While the
    /// pointer is over a results grid, a thread message hook takes each WM_MOUSEHWHEEL as it leaves the queue and
    /// sends it to that grid instead, so the grid scrolls the way it would have. Nothing else is touched, and the
    /// hook is removed as soon as the pointer leaves the grid.
    /// </summary>
    internal static class HorizontalWheel
    {
        private const int WH_GETMESSAGE = 3;
        private const int PM_REMOVE = 1;
        private const int WM_NULL = 0;
        private const int WM_MOUSEHWHEEL = 0x020E;

        private static readonly HookProc Proc = OnMessage; // kept alive while hooked
        private static IntPtr _hook;
        private static WeakReference<Control> _over;
        private static bool _failed;

        public static void Attach(Control grid)
        {
            grid.MouseEnter += OnEnter;
            grid.MouseLeave += OnLeave;
            grid.Disposed += OnLeave;
        }

        private static void OnEnter(object sender, EventArgs e)
        {
            if (!(sender is Control grid) || _failed) return;
            _over = new WeakReference<Control>(grid);
            if (_hook != IntPtr.Zero) return;
            _hook = SetWindowsHookEx(WH_GETMESSAGE, Proc, IntPtr.Zero, GetCurrentThreadId());
            if (_hook == IntPtr.Zero)
            {
                _failed = true;
                Log.Write("Results grid: no message hook for the horizontal wheel (error " + Marshal.GetLastWin32Error() + ")");
            }
        }

        private static void OnLeave(object sender, EventArgs e)
        {
            // Another grid may already have the pointer (enter before leave): its hook stays.
            if (_over != null && _over.TryGetTarget(out var over) && over != sender) return;
            _over = null;
            if (_hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        private static IntPtr OnMessage(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                // MSG: hwnd, then message. Only the message is read for every other message.
                if (code >= 0 && (long)wParam == PM_REMOVE && Marshal.ReadInt32(lParam, IntPtr.Size) == WM_MOUSEHWHEEL &&
                    _over != null && _over.TryGetTarget(out var grid) && !grid.IsDisposed && grid.IsHandleCreated && grid.Visible)
                {
                    var msg = Marshal.PtrToStructure<Msg>(lParam);
                    var original = msg;
                    msg.Message = WM_NULL;
                    Marshal.StructureToPtr(msg, lParam, false);
                    SendMessage(grid.Handle, WM_MOUSEHWHEEL, original.WParam, original.LParam);
                }
            }
            catch (Exception)
            {
                // Never break the message loop; the wheel just does what it did before.
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct Msg
        {
            public IntPtr Hwnd;
            public int Message;
            public IntPtr WParam;
            public IntPtr LParam;
            public int Time;
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
    }
}

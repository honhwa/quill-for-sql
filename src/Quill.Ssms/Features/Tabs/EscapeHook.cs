using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Esc for a modeless window in SSMS. SSMS's message loop treats Esc as one of its own keys before the window
    /// gets it, so WPF's key events never see it there. This thread message hook (installed only while the window
    /// is open) catches Esc as it leaves the queue for the window, swallows it and calls <c>onEscape</c>.
    /// </summary>
    internal sealed class EscapeHook : IDisposable
    {
        private const int WH_GETMESSAGE = 3;
        private const int PM_REMOVE = 1;
        private const int WM_NULL = 0;
        private const int WM_KEYDOWN = 0x0100;
        private const int VK_ESCAPE = 0x1B;

        private readonly Window _window;
        private readonly Action _onEscape;
        private readonly HookProc _proc; // kept alive while hooked
        private IntPtr _hook;

        public EscapeHook(Window window, Action onEscape)
        {
            _window = window;
            _onEscape = onEscape;
            _proc = OnMessage;
            _hook = SetWindowsHookEx(WH_GETMESSAGE, _proc, IntPtr.Zero, GetCurrentThreadId());
            if (_hook == IntPtr.Zero) Log.Write("Tab list: no Esc hook (error " + Marshal.GetLastWin32Error() + ")");
        }

        private IntPtr OnMessage(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0 && (long)wParam == PM_REMOVE)
                {
                    var msg = Marshal.PtrToStructure<Msg>(lParam);
                    if (msg.Message == WM_KEYDOWN && (long)msg.WParam == VK_ESCAPE)
                    {
                        var own = new WindowInteropHelper(_window).Handle;
                        if (own != IntPtr.Zero && (msg.Hwnd == own || IsChild(own, msg.Hwnd)))
                        {
                            msg.Message = WM_NULL;
                            Marshal.StructureToPtr(msg, lParam, false);
                            _window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, _onEscape);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Never break the message loop; Esc just stays SSMS's.
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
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
        private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
    }
}

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Keys for a modeless window in SSMS. SSMS's message loop runs its own shortcuts before a window gets a key, for
    /// the document behind it: Up and Down move the editor's caret, Backspace and Ctrl+V edit its text, and Esc never
    /// arrives. This thread message hook (installed only while the window is open) takes each key message meant for
    /// the window as it leaves the queue and hands it to the window itself (TranslateMessage, DispatchMessage), so
    /// the window's WPF key events see every key and SSMS sees none. Esc calls <c>onEscape</c> instead.
    /// </summary>
    internal sealed class KeyHook : IDisposable
    {
        private const int WH_GETMESSAGE = 3;
        private const int PM_REMOVE = 1;
        private const int WM_NULL = 0;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int VK_ESCAPE = 0x1B;

        private readonly Window _window;
        private readonly Action _onEscape;
        private readonly HookProc _proc; // kept alive while hooked
        private IntPtr _hook;

        public KeyHook(Window window, Action onEscape)
        {
            _window = window;
            _onEscape = onEscape;
            _proc = OnMessage;
            _hook = SetWindowsHookEx(WH_GETMESSAGE, _proc, IntPtr.Zero, GetCurrentThreadId());
            if (_hook == IntPtr.Zero) Log.Write("Tab list: no key hook (error " + Marshal.GetLastWin32Error() + "); SSMS keeps some keys");
        }

        private IntPtr OnMessage(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0 && (long)wParam == PM_REMOVE)
                {
                    var msg = Marshal.PtrToStructure<Msg>(lParam);
                    bool key = msg.Message == WM_KEYDOWN || msg.Message == WM_KEYUP || msg.Message == WM_SYSKEYDOWN || msg.Message == WM_SYSKEYUP;
                    if (key)
                    {
                        var own = new WindowInteropHelper(_window).Handle;
                        if (own != IntPtr.Zero && (msg.Hwnd == own || IsChild(own, msg.Hwnd)))
                        {
                            // The loop gets nothing; the window gets the key.
                            var original = msg;
                            msg.Message = WM_NULL;
                            Marshal.StructureToPtr(msg, lParam, false);
                            if (original.Message == WM_KEYDOWN && (long)original.WParam == VK_ESCAPE)
                            {
                                _window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, _onEscape);
                            }
                            else
                            {
                                TranslateMessage(ref original);
                                DispatchMessage(ref original);
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Never break the message loop; the key just stays SSMS's.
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

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref Msg msg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref Msg msg);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
    }
}

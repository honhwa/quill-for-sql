using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Quill.Settings.Ui
{
    /// <summary>The window around <see cref="MainView"/>: title, size, asking about unsaved changes, and SQL handed over by a second start.</summary>
    internal sealed class MainWindow : Window
    {
        private const int WM_COPYDATA = 0x004A;

        private readonly MainView _view;

        public MainWindow(AppOptions opts)
        {
            Title = "Quill Settings";
            Width = 1440;
            Height = 900;
            MinWidth = 960;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(BackgroundProperty, "Bg.Window");
            try
            {
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/QuillSettings;component/Quill.ico", UriKind.Absolute));
            }
            catch (Exception)
            {
                // The default icon will do.
            }
            _view = new MainView(opts);
            _view.TitleChanged += t => Title = t;
            Content = _view;
            SourceInitialized += (s, e) =>
            {
                Theme.DarkTitleBar(this, Theme.IsDark);
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(Hook);
            };
            // Fit smaller screens.
            var area = SystemParameters.WorkArea;
            if (Width > area.Width - 40) Width = Math.Max(MinWidth, area.Width - 40);
            if (Height > area.Height - 40) Height = Math.Max(MinHeight, area.Height - 40);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_view.ConfirmClose()) e.Cancel = true;
            else _view.StopWatching();
            base.OnClosing(e);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CopyData
        {
            public IntPtr Data;
            public int Length;
            public IntPtr Pointer;
        }

        /// <summary>A second QuillSettings.exe sends its --page, --sample, --connections and --new-snippet here (WM_COPYDATA, "page\nsample\nconnections\nsnippet") and exits.</summary>
        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_COPYDATA) return IntPtr.Zero;
            try
            {
                var cds = Marshal.PtrToStructure<CopyData>(lParam);
                if (cds.Data == (IntPtr)0x51554C4C && cds.Length > 0)
                {
                    var parts = Marshal.PtrToStringUni(cds.Pointer, cds.Length / 2).TrimEnd('\0').Split(new[] { '\n' }, 4);
                    string page = parts[0], path = parts.Length > 1 ? parts[1] : null, connections = parts.Length > 2 ? parts[2] : null;
                    string snippet = parts.Length > 3 ? parts[3] : null;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _view.HandOver(page, path, connections, snippet);
                        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                        Activate();
                    }));
                    handled = true;
                    return (IntPtr)1;
                }
            }
            catch (Exception)
            {
                // A malformed message: ignore it.
            }
            return IntPtr.Zero;
        }
    }
}

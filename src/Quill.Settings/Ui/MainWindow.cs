using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Quill.Settings.Ui
{
    /// <summary>
    /// The window around <see cref="MainView"/>: title, size, asking about unsaved changes, Escape to close, and SQL handed
    /// over by a second start.
    /// It shows at once with "Loading..." and builds the view after its first paint: the view takes about a second (most of it
    /// laying out the formatting options), and a window that appears only then looks like nothing happened.
    /// </summary>
    internal sealed class MainWindow : Window
    {
        private const int WM_COPYDATA = 0x004A;

        private readonly AppOptions _opts;
        private MainView _view;
        private string[] _pendingHandOver;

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
            _opts = opts;
            Content = Placeholder();
            ContentRendered += OnFirstPaint;
            if (string.Equals(opts.Host, "SSMS", StringComparison.OrdinalIgnoreCase)) FollowSsms();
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

        /// <summary>
        /// Opened from SSMS: closes once no SSMS is running, unless something is unsaved. Left open, it went unnoticed and
        /// kept Quill's files in use, so installing an update failed.
        /// </summary>
        private void FollowSsms()
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (s, e) =>
            {
                if (SsmsRunning()) return;
                timer.Stop();
                if (_view == null || !_view.HasUnsavedChanges) Close();
            };
            timer.Start();
        }

        private static bool SsmsRunning()
        {
            var running = Process.GetProcessesByName("Ssms");
            foreach (var p in running) p.Dispose();
            return running.Length > 0;
        }

        /// <summary>The logo and "Loading..." in the window's own colors, while the view is built.</summary>
        private UIElement Placeholder()
        {
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(new Image { Source = Logo(), Width = 48, Height = 48, Margin = new Thickness(0, 0, 0, 14) });
            var text = new TextBlock { Text = "Loading Quill Settings...", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Muted");
            panel.Children.Add(text);
            return panel;
        }

        /// <summary>The icon's 64 px frame (BitmapFrame.Create would pick whichever comes first).</summary>
        private static ImageSource Logo()
        {
            try
            {
                var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/QuillSettings;component/Quill.ico", UriKind.Absolute),
                    BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                return decoder.Frames.OrderBy(f => Math.Abs(f.PixelWidth - 64)).FirstOrDefault();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void OnFirstPaint(object sender, EventArgs e)
        {
            ContentRendered -= OnFirstPaint;
            // After the placeholder is on screen: Background runs once the paint has gone out.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _view = new MainView(_opts);
                _view.TitleChanged += t => Title = t;
                Content = _view;
                if (_pendingHandOver != null) HandOver(_pendingHandOver);
                _pendingHandOver = null;
            }));
        }

        private void HandOver(string[] parts)
        {
            string page = parts[0], path = parts.Length > 1 ? parts[1] : null, connections = parts.Length > 2 ? parts[2] : null;
            string snippet = parts.Length > 3 ? parts[3] : null;
            _view.HandOver(page, path, connections, snippet);
        }

        /// <summary>
        /// Escape closes the window when nothing is unsaved (otherwise the status bar says why it stays). Only an Escape
        /// no control took: closing a list, a drop-down or a suggestion popup, or clearing a search box, comes first.
        /// </summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (_view != null && _view.HasUnsavedChanges)
            {
                _view.UnsavedChangesHint();
                return;
            }
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_view != null && !_view.ConfirmClose()) e.Cancel = true;
            else _view?.StopWatching();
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
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        // Still loading: the view takes it when it is built.
                        if (_view == null) _pendingHandOver = parts;
                        else HandOver(parts);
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

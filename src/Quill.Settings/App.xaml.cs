using System;
using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Quill.Settings.Ui;

namespace Quill.Settings
{
    public partial class App : Application
    {
        private Mutex _single;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var opts = AppOptions.Parse(e.Args);
            if (opts.Screenshot == null) StartJitProfile();
            Theme.Apply(Resources, opts.Dark(Theme.WindowsPrefersDark()));
            if (opts.Theme == "auto") Theme.FollowWindows(Resources);

            if (opts.Screenshot != null)
            {
                // A picture of the window as it opens by default, which leaves the window's own state as it was.
                Ui.NavState.Detached = true;
                Ui.UpdateRow.Detached = true;
                int code = Screenshot(opts);
                Shutdown(code);
                return;
            }

            // One window: a second start (Formatting Settings from SSMS again) hands its SQL to the first one.
            _single = new Mutex(true, @"Local\Quill.Settings", out bool first);
            if (!first && HandOver(opts))
            {
                Shutdown(0);
                return;
            }

            DispatcherUnhandledException += (s, a) =>
            {
                MessageBox.Show("Something went wrong: " + a.Exception.Message, "Quill Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
                a.Handled = true;
            };
            var window = new MainWindow(opts);
            window.Closed += (s, a) => Shutdown(0);
            MainWindow = window;
            window.Show();
        }

        /// <summary>
        /// Multicore JIT: the first start records which methods it compiled (%LocalAppData%\Quill\QuillSettings.startup),
        /// later starts compile them ahead on other cores while the window is built.
        /// </summary>
        private static void StartJitProfile()
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill");
                Directory.CreateDirectory(folder);
                ProfileOptimization.SetProfileRoot(folder);
                ProfileOptimization.StartProfile("QuillSettings.startup");
            }
            catch (Exception)
            {
                // Only slower.
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _single?.Dispose();
            base.OnExit(e);
        }

        // ---------------------------------------------------------------- single instance

        [StructLayout(LayoutKind.Sequential)]
        private struct CopyData
        {
            public IntPtr Data;
            public int Length;
            public IntPtr Pointer;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref CopyData lParam);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        /// <summary>Brings the running window up and passes it --page, --sample and --connections. False when there is no window to hand over to.</summary>
        private static bool HandOver(AppOptions opts)
        {
            using (var self = Process.GetCurrentProcess())
            {
                foreach (var p in Process.GetProcessesByName(self.ProcessName))
                {
                    using (p)
                    {
                        if (p.Id == self.Id || p.MainWindowHandle == IntPtr.Zero) continue;
                        var hwnd = p.MainWindowHandle;
                        if (IsIconic(hwnd)) ShowWindow(hwnd, 9);
                        SetForegroundWindow(hwnd);
                        if (!string.IsNullOrEmpty(opts.SamplePath) || !string.IsNullOrEmpty(opts.Page) || !string.IsNullOrEmpty(opts.ConnectionsPath) || !string.IsNullOrEmpty(opts.NewSnippetPath))
                        {
                            string message = (opts.Page ?? "") + "\n" + (opts.SamplePath ?? "") + "\n" + (opts.ConnectionsPath ?? "") + "\n" + (opts.NewSnippetPath ?? "");
                            var text = Marshal.StringToHGlobalUni(message);
                            try
                            {
                                var cds = new CopyData { Data = (IntPtr)0x51554C4C, Length = (message.Length + 1) * 2, Pointer = text };
                                SendMessage(hwnd, 0x004A, IntPtr.Zero, ref cds);
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(text);
                            }
                        }
                        return true;
                    }
                }
            }
            return false;
        }

        // ---------------------------------------------------------------- screenshot mode

        /// <summary>Lays the view out offscreen, waits for the preview, and writes it to a PNG. No window is shown.</summary>
        private static int Screenshot(AppOptions opts)
        {
            try
            {
                TableEditor.OpenAtStart = opts.OpenCard;
                var view = new MainView(opts) { Width = opts.Width, Height = opts.Height };
                var size = new Size(opts.Width, opts.Height);
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
                view.Prepare(opts);
                Settle(view, size);
                if (opts.SimulateSettingsEdits) view.SimulateSettingsEdits();
                if (opts.SimulateChange)
                {
                    view.SimulateChange();
                    Settle(view, size);
                }
                Settle(view, size);
                Pump();
                view.UpdateLayout();
                var bmp = new RenderTargetBitmap(opts.Width, opts.Height, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(view);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(opts.Screenshot)));
                using (var f = File.Create(opts.Screenshot)) png.Save(f);
                view.StopWatching();
                return 0;
            }
            catch (Exception ex)
            {
                try
                {
                    File.WriteAllText(opts.Screenshot + ".error.txt", ex.ToString());
                }
                catch (Exception)
                {
                    // Nowhere to report it.
                }
                return 1;
            }
        }

        /// <summary>Pumps until the previews are in and the layout is still.</summary>
        private static void Settle(MainView view, Size size)
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            int quiet = 0;
            while (DateTime.UtcNow < until && quiet < 5)
            {
                Pump();
                Thread.Sleep(30);
                quiet = view.IsBusy ? 0 : quiet + 1;
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
            }
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Quill.Core.Updates;
using Quill.Ssms.Features.Tabs;
using Quill.Wpf;

namespace Quill.Ssms.Features.Updates
{
    /// <summary>
    /// Quill's update dialog (modal, in SSMS's light or dark look). It moves through: checking (Check for
    /// Updates), up to date or failed, a release on offer (notes; Update, Skip this version, Later), downloading,
    /// and ready to install: Close SSMS and update, or Update when I close SSMS. Either way Setup starts now (the
    /// admin prompt comes while you are here) and waits minimized until SSMS has closed. A download whose Setup
    /// never finished (a restart while it waited) is offered again when SSMS next starts. Quill > About Quill opens
    /// it on Quill's version and links, with Check for Updates.
    /// </summary>
    internal sealed class UpdateWindow : Window
    {
        private static UpdateWindow _open;

        private readonly TabTheme _t;
        private readonly StackPanel _body = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        private CancellationTokenSource _download;
        private readonly List<Button> _buttons = new List<Button>();
        private Button _pressed;

        private UpdateWindow()
        {
            _t = TabTheme.Current();
            Title = "Quill Updates";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = _t.Window;
            Foreground = _t.Text;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;
            Content = _body;
            ThemeStyles.TitleBar(this, _t);
            Closing += (s, e) => _download?.Cancel();
            Closed += (s, e) =>
            {
                if (ReferenceEquals(_open, this)) _open = null;
            };
        }

        /// <summary>Quill > Check for Updates: checks now and shows what it found.</summary>
        public static void ShowChecking() => Open(w => w.Check());

        /// <summary>The notification was clicked: the release on offer.</summary>
        public static void ShowOffer(ReleaseInfo release) => Open(w => w.Offer(release));

        /// <summary>Quill > About Quill.</summary>
        public static void ShowAbout() => Open(w => w.About());

        /// <summary>A download that was never installed: straight to the choice of when.</summary>
        public static void ShowReady(PendingUpdate pending) => Open(w => w.Ready(pending.Version, pending.Path));

        private static void Open(Action<UpdateWindow> start)
        {
            try
            {
                QuillHost.EnsureInitialized();
                if (_open != null)
                {
                    _open.Activate();
                    return;
                }
                var w = new UpdateWindow();
                _open = w;
                TabTheme.OwnBySsms(w);
                start(w);
                w.ShowDialog();
            }
            catch (Exception ex)
            {
                _open = null;
                Log.Error("Updates: window", ex);
                QuillHost.SetStatus("Quill: could not open the update window - " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- states

        private void About()
        {
            Title = "About Quill";
            _body.Children.Clear();
            var head = new DockPanel();
            var logo = Logo();
            if (logo != null)
            {
                var image = new Image { Source = logo, Width = 56, Height = 56, Margin = new Thickness(0, 2, 18, 0), VerticalAlignment = VerticalAlignment.Top };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                DockPanel.SetDock(image, Dock.Left);
                head.Children.Add(image);
            }
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = "Quill " + UpdateFeature.Installed, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = _t.Strong });
            text.Children.Add(new TextBlock
            {
                Text = "T-SQL formatting, IntelliSense and query window tools for SQL Server Management Studio.",
                Foreground = _t.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            });
            var links = new TextBlock { Margin = new Thickness(0, 12, 0, 0), Foreground = _t.Faint };
            links.Inlines.Add(Link("What's new in " + UpdateFeature.Installed, ProjectUrl + "/releases/tag/v" + UpdateFeature.Installed));
            links.Inlines.Add(new Run("   |   "));
            links.Inlines.Add(Link("Project page", ProjectUrl));
            links.Inlines.Add(new Run("   |   "));
            links.Inlines.Add(Link("Report a problem", ProjectUrl + "/issues"));
            text.Children.Add(links);
            text.Children.Add(new TextBlock { Text = "MIT license. Copyright (c) 2026 Quill contributors.", Foreground = _t.Faint, Margin = new Thickness(0, 12, 0, 0) });
            head.Children.Add(text);
            _body.Children.Add(head);
            AddButtons(("Check for Updates", false, Check), ("Close", true, Close));
        }

        private static string ProjectUrl => "https://github.com/" + Releases.Repository;

        /// <summary>Quill's logo (Setup's), or null.</summary>
        private static ImageSource Logo()
        {
            try
            {
                using (var stream = typeof(UpdateWindow).Assembly.GetManifestResourceStream("QuillLogo.png"))
                {
                    if (stream == null) return null;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception ex)
            {
                Log.Error("About: logo", ex);
                return null;
            }
        }

        private void Check()
        {
            Title = "Quill Updates";
            Show("Checking for updates...", $"You have Quill {UpdateFeature.Installed}.", null, ("Cancel", false, Close));
            var ui = Dispatcher;
            Task.Run(() => UpdateFeature.FetchReleases()).ContinueWith(t => ui.BeginInvoke(new Action(() =>
            {
                if (!IsVisible) return;
                if (t.IsFaulted)
                {
                    var error = t.Exception?.GetBaseException();
                    Log.Write("Updates: Check for Updates failed - " + UpdateFeature.Describe(error));
                    Show("Could not check for updates", UpdateFeature.Describe(error), null, ("OK", true, Close));
                    AddLink("Open the releases page", Releases.PageUrl);
                    return;
                }
                UpdateFeature.RememberCheck();
                var newer = Releases.NewerThan(t.Result, UpdateFeature.Installed, UpdateFeature.Settings.IncludePrereleases);
                Log.Write($"Updates: Check for Updates, installed {UpdateFeature.Installed}, " + (newer == null ? "no newer release" : $"{newer.Version} available"));
                if (newer != null)
                {
                    Offer(newer);
                    return;
                }
                Show("Quill is up to date", $"You have Quill {UpdateFeature.Installed}, the latest release.", null, ("OK", true, Close));
            })));
        }

        private void Offer(ReleaseInfo release)
        {
            string when = release.PublishedUtc != null ? "Released " + release.PublishedUtc.Value.ToLocalTime().ToString("MMM d, yyyy") + ". " : "";
            Show($"Quill {release.Version} is available" + (release.Prerelease ? " (pre-release)" : ""),
                $"{when}You have {UpdateFeature.Installed}.",
                PlainText(release.WhatsNew),
                ("Later", false, Close),
                ("Skip this version", false, () =>
                {
                    UpdateFeature.Skip(release);
                    Close();
                }),
                ("Update", true, () =>
                {
                    var downloaded = ReleaseClient.Downloaded(release.Version);
                    if (downloaded != null) Ready(release.Version, downloaded);
                    else Download(release);
                }));
            AddLink("Release page", release.PageUrl);
            AddNote("Update downloads Setup from GitHub and checks it against GitHub's SHA-256. Then you choose when it installs.");
        }

        private void Download(ReleaseInfo release)
        {
            _download = new CancellationTokenSource();
            var cancel = _download.Token;
            var status = Show("Downloading Quill " + release.Version + "...", "Starting...", null, ("Cancel", false, Close));
            var ui = Dispatcher;
            Task.Run(() => UpdateFeature.Download(release, (read, total) => ui.BeginInvoke(new Action(() =>
            {
                status.Text = total > 0 ? $"{read / 1048576.0:0.0} of {total / 1048576.0:0.0} MB" : $"{read / 1048576.0:0.0} MB";
            })), cancel), cancel).ContinueWith(t => ui.BeginInvoke(new Action(() =>
            {
                if (!IsVisible || cancel.IsCancellationRequested) return;
                if (t.IsFaulted)
                {
                    var error = t.Exception?.GetBaseException();
                    Log.Write("Updates: download failed - " + UpdateFeature.Describe(error));
                    Show("The download did not work", UpdateFeature.Describe(error), null, ("Close", false, Close), ("Try again", true, () => Download(release)));
                    AddLink("Release page", release.PageUrl);
                    return;
                }
                Ready(release.Version, t.Result);
            })));
        }

        /// <summary>Downloaded: install now (SSMS closes) or when SSMS closes anyway.</summary>
        private void Ready(Version version, string path)
        {
            Show($"Quill {version} is ready to install",
                "Quill updates while SSMS is closed, since SSMS loads Quill only when it starts.",
                null,
                ("Update when I close SSMS", false, () => Start(version, path, closeSsms: false)),
                ("Close SSMS and update", true, () => Start(version, path, closeSsms: true)));
            AddNote("Either way, Windows asks for admin rights now. Setup then waits in the taskbar and updates Quill in this SSMS once it has closed, " +
                    "with nothing to answer. Close SSMS and update opens SSMS again afterwards; closing asks about unsaved windows the usual way.");
        }

        /// <summary>
        /// Starts Setup on its own thread: Windows can take a few seconds to put up the admin prompt (and holds the
        /// caller until it is answered), so the pressed button turns meanwhile instead of SSMS freezing.
        /// </summary>
        private void Start(Version version, string path, bool closeSsms)
        {
            Busy(_pressed);
            var ui = Dispatcher;
            var starter = new Thread(() =>
            {
                bool started = false;
                Exception error = null;
                try
                {
                    started = UpdateFeature.StartSetup(path, reopen: closeSsms);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                ui.BeginInvoke(new Action(() => Started(version, path, closeSsms, started, error)));
            }) { IsBackground = true, Name = "Quill: starting Setup" };
            starter.SetApartmentState(ApartmentState.STA); // ShellExecute may use COM
            starter.Start();
        }

        private void Started(Version version, string path, bool closeSsms, bool started, Exception error)
        {
            if (!started)
            {
                if (error != null) Log.Error("Updates: starting Setup", error);
                if (!IsVisible) return;
                Show("Setup did not start", error != null ? "Windows could not start Setup: " + error.Message : "Windows asks for admin rights to update Quill, and the request was declined.", null,
                    ("Close", false, Close), ("Try again", true, () => Ready(version, path)));
                return;
            }
            if (IsVisible) Close();
            if (closeSsms) Dispatcher.BeginInvoke(new Action(UpdateFeature.CloseSsms)); // after this dialog is gone
            else QuillHost.SetStatus($"Quill {version} installs when you close SSMS.");
        }

        /// <summary>Release notes without Markdown's heading marks and bold stars.</summary>
        private static string PlainText(string markdown)
        {
            var lines = (markdown ?? "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();
                if (line.StartsWith("#", StringComparison.Ordinal)) line = line.TrimStart('#').TrimStart();
                lines[i] = line.Replace("**", "");
            }
            return string.Join(Environment.NewLine, lines);
        }

        // ---------------------------------------------------------------- layout

        /// <summary>Puts up a state: title, a line under it, optional notes, and buttons (the last one is the default). Returns the line, for progress.</summary>
        private TextBlock Show(string title, string line, string notes, params (string Text, bool Accent, Action Click)[] buttons)
        {
            _body.Children.Clear();
            _body.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = _t.Strong, TextWrapping = TextWrapping.Wrap });
            var sub = new TextBlock { Text = line, Foreground = _t.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            _body.Children.Add(sub);
            if (!string.IsNullOrWhiteSpace(notes))
            {
                _body.Children.Add(new TextBox
                {
                    Text = notes,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = 320,
                    MinHeight = 60,
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 12, 0, 0),
                    Background = _t.Editor,
                    Foreground = _t.Text,
                    BorderBrush = _t.Border,
                    SelectionBrush = _t.Selected,
                    CaretBrush = _t.Text,
                });
            }
            AddButtons(buttons);
            return sub;
        }

        /// <summary>The buttons at the bottom right (the last one is the default).</summary>
        private void AddButtons(params (string Text, bool Accent, Action Click)[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            _buttons.Clear();
            Button last = null;
            foreach (var b in buttons)
            {
                var button = _t.Button(b.Text, b.Accent);
                button.Margin = new Thickness(8, 0, 0, 0);
                var click = b.Click;
                button.Click += (s, e) =>
                {
                    _pressed = button;
                    click();
                };
                _buttons.Add(button);
                if (b.Text == "Cancel" || b.Text == "Later" || b.Text == "Close") button.IsCancel = true;
                row.Children.Add(button);
                last = button;
            }
            if (last != null) last.IsDefault = true;
            _body.Children.Add(row);
            if (last != null) Dispatcher.BeginInvoke(new Action(() => last.Focus()));
        }

        /// <summary>Work has started: the pressed button shows a spinner and takes no more clicks, the others are off.</summary>
        private void Busy(Button pressed)
        {
            foreach (var b in _buttons)
            {
                if (b != pressed)
                {
                    b.IsEnabled = false;
                    b.Opacity = 0.5;
                    continue;
                }
                b.IsHitTestVisible = false;
                b.IsDefault = false;
                b.IsCancel = false;
                if (b.Content is Border border && border.Child is TextBlock label)
                {
                    border.Child = null;
                    var line = new StackPanel { Orientation = Orientation.Horizontal };
                    line.Children.Add(new Spinner(label.Foreground) { Margin = new Thickness(0, 0, 7, 0) });
                    line.Children.Add(label);
                    border.Child = line;
                }
            }
        }

        /// <summary>A link under the line (before the notes and buttons).</summary>
        private void AddLink(string text, string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            _body.Children.Insert(2, new TextBlock(Link(text, url)) { Margin = new Thickness(0, 4, 0, 0) });
        }

        private Hyperlink Link(string text, string url)
        {
            var link = new Hyperlink(new Run(text)) { Foreground = _t.Accent, TextDecorations = null, Cursor = Cursors.Hand };
            link.Click += (s, e) =>
            {
                try
                {
                    using (Process.Start(url))
                    {
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Updates: opening " + url, ex);
                }
            };
            return link;
        }

        /// <summary>A faint note above the buttons.</summary>
        private void AddNote(string text)
        {
            _body.Children.Insert(_body.Children.Count - 1, new TextBlock
            {
                Text = text,
                Foreground = _t.Faint,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
            });
        }
    }
}

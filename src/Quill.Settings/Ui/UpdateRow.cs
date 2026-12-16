using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Quill.Core.Tabs;
using Quill.Core.Updates;

namespace Quill.Settings.Ui
{
    /// <summary>
    /// The card at the top of the Updates page: the installed version, when Quill last checked, Check now, and what
    /// it found. A newer release can be downloaded here and installed the same way as from SSMS: Setup updates the
    /// SSMS this Quill Settings belongs to, from the taskbar and asking nothing, once that SSMS has closed (Close SSMS
    /// and update closes it now, and opens it again after). It asks Quill Settings to close too, since it can't
    /// replace Quill's files while they run.
    /// </summary>
    internal sealed class UpdateRow : Row
    {
        private enum Stage { Idle, Checking, Latest, Failed, Available, Downloading, Ready, Started }

        /// <summary>Screenshot mode: no state file is read and GitHub is not asked.</summary>
        public static bool Detached { get; set; }

        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private Stage _stage;
        private int _busy; // 1: the first button is starting Setup, 2: the second
        private string _message = "";
        private ReleaseInfo _release;
        private Version _readyVersion;
        private string _readyPath;
        private string _lastChecked = "";

        public UpdateRow(string page)
        {
            Page = page;
            if (Detached) return;
            ReadLastCheck();
            try
            {
                // A download that never got installed: ready to go, no need to ask GitHub first.
                var pending = ReleaseClient.Pending(Installed);
                if (pending != null && !ReleaseClient.SetupRunning()) SetReady(pending.Version, pending.Path, "It was downloaded but not installed yet.");
            }
            catch (Exception)
            {
                // Check now still works.
            }
        }

        /// <summary>Whether Check now also offers pre-releases (the setting as it is in the window, saved or not).</summary>
        public Func<bool> IncludePrereleases { get; set; } = () => false;

        public static Version Installed => Releases.Normalize(typeof(UpdateRow).Assembly.GetName().Version);

        private static string Agent => "Quill-Settings/" + Installed;

        // ---------------------------------------------------------------- what the card shows

        public string InstalledText => $"Quill {Installed} is installed.";
        public string LastCheckedText => _lastChecked;
        public Visibility LastCheckedVisibility => string.IsNullOrEmpty(_lastChecked) ? Visibility.Collapsed : Visibility.Visible;

        public bool CanCheck => _stage != Stage.Checking && _stage != Stage.Downloading && _stage != Stage.Started && _busy == 0;
        public string CheckLabel => _stage == Stage.Checking ? "Checking..." : "Check now";

        public string Title => _stage == Stage.Available || _stage == Stage.Downloading
            ? $"Quill {_release.Version} is available" + (_release.Prerelease ? " (pre-release)" : "") + Released
            : _stage == Stage.Ready ? $"Quill {_readyVersion} is ready to install" : "";
        public Visibility TitleVisibility => string.IsNullOrEmpty(Title) ? Visibility.Collapsed : Visibility.Visible;

        private string Released => _release?.PublishedUtc != null ? ", released " + _release.PublishedUtc.Value.ToLocalTime().ToString("MMM d, yyyy") : "";

        /// <summary>The release notes as help text: headings in bold, the list as bullets, at most a dozen lines.</summary>
        public string Notes
        {
            get
            {
                if (_release == null || (_stage != Stage.Available && _stage != Stage.Downloading)) return "";
                var lines = (_release.WhatsNew ?? "").Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
                var shown = lines.Take(12).Select(l => l.StartsWith("#", StringComparison.Ordinal) ? "**" + l.TrimStart('#').Trim() + "**" : l.Replace("**", "")).ToList();
                if (lines.Count > 12) shown.Add($"... and {lines.Count - 12} more on the release page.");
                return string.Join("\n", shown);
            }
        }
        public Visibility NotesVisibility => string.IsNullOrEmpty(Notes) ? Visibility.Collapsed : Visibility.Visible;

        public string Message => _message;
        public Visibility MessageVisibility => string.IsNullOrEmpty(_message) ? Visibility.Collapsed : Visibility.Visible;
        public bool IsError => _stage == Stage.Failed;
        public bool IsGood => _stage == Stage.Latest;

        public string PrimaryLabel => _stage == Stage.Available ? "Update" : _stage == Stage.Ready ? (SsmsOpen() ? "Close SSMS and update" : "Update now") : "";
        public Visibility PrimaryVisibility => string.IsNullOrEmpty(PrimaryLabel) ? Visibility.Collapsed : Visibility.Visible;
        public string SecondaryLabel => _stage == Stage.Ready && SsmsOpen() ? "Update when I close SSMS" : "";
        public Visibility SecondaryVisibility => string.IsNullOrEmpty(SecondaryLabel) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ReleasePageVisibility => _release != null && (_stage == Stage.Available || _stage == Stage.Downloading || _stage == Stage.Ready) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ActionsVisibility => PrimaryVisibility == Visibility.Visible || ReleasePageVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Setup is starting (Windows' admin prompt can take a few seconds): the pressed button turns, the other is off.</summary>
        public bool Idle => _busy == 0;
        public bool PrimaryEnabled => _busy != 2;
        public bool SecondaryEnabled => _busy != 1;
        public Visibility PrimarySpinner => _busy == 1 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SecondarySpinner => _busy == 2 ? Visibility.Visible : Visibility.Collapsed;

        // ---------------------------------------------------------------- actions

        public void Check()
        {
            if (!CanCheck || Detached) return;
            Set(Stage.Checking, "");
            Task.Run(() => ReleaseClient.Fetch(Agent)).ContinueWith(t => _ui.BeginInvoke(new Action(() =>
            {
                if (t.IsFaulted)
                {
                    Set(Stage.Failed, "Could not check: " + ReleaseClient.Describe(t.Exception?.GetBaseException()));
                    return;
                }
                RememberCheck();
                _release = Releases.NewerThan(t.Result, Installed, IncludePrereleases());
                if (_release == null) Set(Stage.Latest, "You have the latest version.");
                else Set(Stage.Available, "");
            })));
        }

        /// <summary>Update (download it), or the first choice once it is downloaded.</summary>
        public void Primary()
        {
            if (_stage == Stage.Available) Download();
            else if (_stage == Stage.Ready) Install(closeSsms: SsmsOpen(), button: 1);
        }

        /// <summary>Update when I close SSMS.</summary>
        public void Secondary()
        {
            if (_stage == Stage.Ready) Install(closeSsms: false, button: 2);
        }

        public void OpenReleasePage() => Open(_release?.PageUrl ?? Releases.PageUrl);

        private void Download()
        {
            var release = _release;
            var downloaded = ReleaseClient.Downloaded(release.Version);
            if (downloaded != null)
            {
                SetReady(release.Version, downloaded, "");
                return;
            }
            Set(Stage.Downloading, "Downloading...");
            Task.Run(() => ReleaseClient.Download(release, Agent, (read, total) => _ui.BeginInvoke(new Action(() =>
            {
                _message = total > 0 ? $"Downloading: {read / 1048576.0:0.0} of {total / 1048576.0:0.0} MB" : $"Downloading: {read / 1048576.0:0.0} MB";
                Raise(nameof(Message));
            })), CancellationToken.None)).ContinueWith(t => _ui.BeginInvoke(new Action(() =>
            {
                if (t.IsFaulted)
                {
                    Set(Stage.Failed, "The download did not work: " + ReleaseClient.Describe(t.Exception?.GetBaseException()));
                    return;
                }
                SetReady(release.Version, t.Result, "");
            })));
        }

        private void SetReady(Version version, string path, string note)
        {
            _readyVersion = version;
            _readyPath = path;
            Set(Stage.Ready, (note.Length > 0 ? note + " " : "") +
                "Quill updates while SSMS and Quill Settings are closed. Windows asks for admin rights first, then Setup waits in the taskbar until they have.");
        }

        /// <summary>
        /// Starts Setup on its own thread: Windows can take a few seconds to put up the admin prompt (and holds the
        /// caller until it is answered), and the window should not freeze meanwhile.
        /// </summary>
        private void Install(bool closeSsms, int button)
        {
            if (_busy != 0) return;
            _busy = button;
            RaiseAll();
            string path = _readyPath;
            var starter = new Thread(() =>
            {
                bool started = false;
                Exception error = null;
                try
                {
                    started = ReleaseClient.StartSetup(path, null, OwnSsms, reopen: closeSsms);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                _ui.BeginInvoke(new Action(() => SetupStarted(closeSsms, started, error)));
            }) { IsBackground = true, Name = "Quill Settings: starting Setup" };
            starter.SetApartmentState(ApartmentState.STA); // ShellExecute may use COM
            starter.Start();
        }

        private void SetupStarted(bool closeSsms, bool started, Exception error)
        {
            _busy = 0;
            if (!started)
            {
                _message = error != null
                    ? "Setup did not start: " + error.Message
                    : "Setup did not start: Windows asks for admin rights to update Quill, and the request was declined.";
                RaiseAll();
                return;
            }
            if (closeSsms)
            {
                foreach (var p in Process.GetProcessesByName("Ssms"))
                {
                    using (p)
                    {
                        try
                        {
                            if (IsOwnSsms(p)) p.CloseMainWindow(); // SSMS asks about unsaved windows the usual way
                        }
                        catch (Exception)
                        {
                            // Closed already.
                        }
                    }
                }
            }
            Set(Stage.Started, closeSsms
                ? "Setup is waiting for SSMS to close. Then it asks Quill Settings to close, updates Quill and opens SSMS again."
                : SsmsOpen() ? $"Quill {_readyVersion} installs when you close SSMS. Setup waits in the taskbar." : "Setup is updating Quill: it asks Quill Settings to close first.");
        }

        // ---------------------------------------------------------------- helpers

        private void Set(Stage stage, string message)
        {
            _stage = stage;
            _message = message;
            RaiseAll();
        }

        /// <summary>The SSMS this Quill Settings belongs to is open.</summary>
        private static bool SsmsOpen()
        {
            bool open = false;
            foreach (var p in Process.GetProcessesByName("Ssms"))
            {
                using (p) open |= IsOwnSsms(p);
            }
            return open;
        }

        /// <summary>
        /// The Common7\IDE folder of the SSMS this Quill Settings belongs to (it runs from that SSMS's
        /// Extensions\Quill), or null when it runs from elsewhere: then every SSMS counts, and Setup offers every install.
        /// </summary>
        private static string OwnSsms
        {
            get
            {
                try
                {
                    string quill = Path.GetDirectoryName(typeof(UpdateRow).Assembly.Location);
                    string extensions = Path.GetDirectoryName(quill);
                    if (!string.Equals(Path.GetFileName(quill), "Quill", StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(Path.GetFileName(extensions), "Extensions", StringComparison.OrdinalIgnoreCase)) return null;
                    return Path.GetDirectoryName(extensions);
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        private static bool IsOwnSsms(Process p)
        {
            string own = OwnSsms;
            if (own == null) return true;
            try
            {
                return string.Equals(Path.GetDirectoryName(p.MainModule.FileName).TrimEnd('\\'), own.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return true; // Windows won't say where it runs from: count it, to be safe
            }
        }

        private void ReadLastCheck()
        {
            try
            {
                var last = UpdateState.Read().LastCheckUtc;
                _lastChecked = last == null ? "Not checked yet." : "Last checked " + TabSearch.Ago(last.Value, DateTime.UtcNow) + ".";
            }
            catch (Exception)
            {
                _lastChecked = "";
            }
        }

        private void RememberCheck()
        {
            try
            {
                var state = UpdateState.Read();
                state.LastCheckUtc = DateTime.UtcNow;
                state.Write();
            }
            catch (Exception)
            {
                // Only the "last checked" line is affected.
            }
            _lastChecked = "Last checked just now.";
        }

        private static void Open(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception)
            {
                // Nothing to open it with.
            }
        }
    }
}

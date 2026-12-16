using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Quill.Core.Settings;
using Quill.Core.Updates;
using Quill.Ssms.Features.Execution;

namespace Quill.Ssms.Features.Updates
{
    /// <summary>
    /// Update checks (settings.updates): a little after SSMS starts, then hourly, Quill checks whether a check is
    /// due (Releases.IsDue) and asks GitHub for its releases. A newer one is announced in a notification (at most
    /// once a day per version, never for a skipped one), whose click opens <see cref="UpdateWindow"/>. Update
    /// downloads that release's Quill-Setup.exe, checks it against the SHA-256 GitHub lists, and starts it with
    /// /update: Setup waits for SSMS to close, updates what has Quill, and offers to open SSMS again.
    /// </summary>
    internal static class UpdateFeature
    {
        private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(40);
        private static readonly TimeSpan Tick = TimeSpan.FromHours(1);
        private static DispatcherTimer _timer;
        private static int _checking;

        /// <summary>The installed Quill (this assembly's version: major.minor.build).</summary>
        public static Version Installed => Releases.Normalize(typeof(UpdateFeature).Assembly.GetName().Version);

        public static UpdateSettings Settings => QuillHost.Engine.Settings.Updates ?? new UpdateSettings();

        /// <summary>Called once when Quill starts with SSMS (FeatureHub.StartGlobal, UI thread).</summary>
        public static void Start()
        {
            if (_timer != null) return;
            bool first = true;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstCheckDelay };
            _timer.Tick += (s, e) =>
            {
                bool startup = first;
                first = false;
                _timer.Interval = Tick;
                if (startup && (AnnounceUpdated() || OfferPending())) return;
                CheckIfDue(startup);
            };
            _timer.Start();
        }

        public static void Stop() => _timer?.Stop();

        private static void CheckIfDue(bool atStartup)
        {
            try
            {
                var state = UpdateState.Read();
                if (!Releases.IsDue(Settings, state.LastCheckUtc, DateTime.UtcNow, atStartup)) return;
                if (Interlocked.Exchange(ref _checking, 1) == 1) return;
                var ui = Dispatcher.CurrentDispatcher;
                Task.Run(() => FetchReleases()).ContinueWith(t => ui.BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _checking, 0);
                    if (t.IsFaulted)
                    {
                        var error = t.Exception?.GetBaseException();
                        QuillHost.LogOnce("update-check:" + error?.Message, "Updates: the check failed - " + Describe(error));
                        return;
                    }
                    OnChecked(t.Result);
                })));
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _checking, 0);
                Log.Error("Updates: check", ex);
            }
        }

        /// <summary>An automatic check came back: remember when, and announce a newer release.</summary>
        private static void OnChecked(List<ReleaseInfo> releases)
        {
            var now = DateTime.UtcNow;
            var state = UpdateState.Read();
            state.LastCheckUtc = now;
            var newer = Releases.NewerThan(releases, Installed, Settings.IncludePrereleases);
            Log.Write($"Updates: checked GitHub, installed {Installed}, " + (newer == null ? "no newer release" : $"{newer.Version} available") +
                      (newer != null && newer.Version.ToString() == state.SkippedVersion ? " (skipped)" : ""));
            bool tell = state.ShouldNotify(newer, now);
            if (tell)
            {
                state.NotifiedVersion = newer.Version.ToString();
                state.NotifiedUtc = now;
            }
            Save(state);
            if (tell) Announce(newer);
        }

        private static void Announce(ReleaseInfo release)
        {
            var content = new ToastContent
            {
                Title = $"Quill {release.Version} is available",
                Accent = Color.FromRgb(0x1E, 0x88, 0xE5),
                DurationSeconds = 30,
            };
            content.Lines.Add($"You have {Installed}." + (release.Prerelease ? " This one is a pre-release." : ""));
            content.Lines.Add("Click to see what's new and update.");
            IntPtr owner = IntPtr.Zero;
            try
            {
                var main = Application.Current?.MainWindow;
                if (main != null) owner = new WindowInteropHelper(main).Handle;
            }
            catch (Exception)
            {
                // Any screen will do.
            }
            NotificationToast.Show(content, () => UpdateWindow.ShowOffer(release), owner);
        }

        /// <summary>
        /// At startup: a downloaded update that never got installed (the PC restarted while Setup waited for SSMS, or
        /// admin rights were declined) is offered again, ready to go. True when it was.
        /// </summary>
        private static bool OfferPending()
        {
            try
            {
                var pending = ReleaseClient.Pending(Installed);
                if (pending == null || ReleaseClient.SetupRunning()) return false;
                Log.Write($"Updates: {pending.Version} was downloaded but not installed, offering it again");
                var state = UpdateState.Read();
                state.NotifiedVersion = pending.Version.ToString();
                state.NotifiedUtc = DateTime.UtcNow;
                Save(state);
                var content = new ToastContent
                {
                    Title = $"Quill {pending.Version} is ready to install",
                    Accent = Color.FromRgb(0x1E, 0x88, 0xE5),
                    DurationSeconds = 30,
                };
                content.Lines.Add("It was downloaded but not installed yet.");
                content.Lines.Add("Click to choose when it installs.");
                NotificationToast.Show(content, () => UpdateWindow.ShowReady(pending), OwnerHandle());
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Updates: pending download", ex);
                return false;
            }
        }

        private static IntPtr OwnerHandle()
        {
            try
            {
                var main = Application.Current?.MainWindow;
                if (main != null) return new WindowInteropHelper(main).Handle;
            }
            catch (Exception)
            {
                // Any screen will do.
            }
            return IntPtr.Zero;
        }

        /// <summary>Quill > Check for Updates.</summary>
        public static void CheckNow() => UpdateWindow.ShowChecking();

        private static string Agent => "Quill-SSMS/" + Installed;

        /// <summary>The releases on GitHub (a worker thread). Throws with a readable message when GitHub cannot be reached.</summary>
        public static List<ReleaseInfo> FetchReleases() => ReleaseClient.Fetch(Agent);

        /// <summary>Downloads and checks the release's Setup (a worker thread); see <see cref="ReleaseClient.Download"/>.</summary>
        public static string Download(ReleaseInfo release, Action<long, long> progress, CancellationToken cancel) =>
            ReleaseClient.Download(release, Agent, progress, cancel, Log.Write);

        /// <summary>Starts the downloaded Setup in update mode (it asks for admin rights). False when the UAC prompt was declined.</summary>
        /// <summary>Starts Setup to update this SSMS alone, asking nothing; <paramref name="reopen"/>: open it again afterwards.</summary>
        public static bool StartSetup(string path, bool reopen) => ReleaseClient.StartSetup(path, Log.Write, IdeFolder, reopen);

        /// <summary>This SSMS's Common7\IDE folder, or null.</summary>
        private static string IdeFolder
        {
            get
            {
                try
                {
                    using (var self = Process.GetCurrentProcess()) return Path.GetDirectoryName(self.MainModule.FileName);
                }
                catch (Exception)
                {
                    return null; // Setup then offers every install
                }
            }
        }

        /// <summary>
        /// At startup: Quill was updated since this SSMS last ran (usually unattended, as SSMS closed). A note says so,
        /// and clicking it shows what's new. True when it was shown.
        /// </summary>
        private static bool AnnounceUpdated()
        {
            try
            {
                string folder = IdeFolder;
                if (folder == null) return false;
                string key = ReleaseClient.FolderKey(folder);
                var state = UpdateState.Read();
                state.Ran.TryGetValue(key, out string before);
                string now = Installed.ToString();
                if (before == now) return false;
                state.Ran[key] = now;
                Save(state);
                var previous = Releases.Normalize(Releases.ParseVersion(before ?? ""));
                if (previous == null || previous >= Installed) return false; // first start with Quill, or older again
                Log.Write($"Updates: Quill {previous} -> {Installed} since this SSMS last ran");
                var content = new ToastContent
                {
                    Title = $"Quill updated to {Installed}",
                    Accent = Color.FromRgb(0x2E, 0x9E, 0x5B),
                    DurationSeconds = 12,
                };
                content.Lines.Add("Click to see what's new.");
                string page = Releases.PageUrl + "/tag/v" + Installed;
                NotificationToast.Show(content, () =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Updates: opening the release page", ex);
                    }
                }, OwnerHandle());
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Updates: announcing the update", ex);
                return false;
            }
        }

        /// <summary>"Skip this version": not announced again (Check for Updates still shows it).</summary>
        public static void Skip(ReleaseInfo release)
        {
            var state = UpdateState.Read();
            state.SkippedVersion = release.Version.ToString();
            Save(state);
            Log.Write("Updates: skipping " + release.Version);
        }

        /// <summary>A manual check came back: it counts as the last check.</summary>
        public static void RememberCheck()
        {
            var state = UpdateState.Read();
            state.LastCheckUtc = DateTime.UtcNow;
            Save(state);
        }

        /// <summary>Closes SSMS the normal way (it asks about unsaved windows, and may stay open).</summary>
        public static void CloseSsms()
        {
            try
            {
                var dte = Interop.Dte.Get();
                if (dte != null) Interop.Late.Call(dte, "Quit");
                else Application.Current?.MainWindow?.Close();
            }
            catch (Exception ex)
            {
                Log.Error("Updates: closing SSMS", ex);
                QuillHost.SetStatus("Quill: could not close SSMS - close it yourself to finish the update");
            }
        }

        public static string Describe(Exception ex) => ReleaseClient.Describe(ex);

        private static void Save(UpdateState state)
        {
            try
            {
                state.Write();
            }
            catch (Exception ex)
            {
                Log.Error("Updates: saving state", ex);
            }
        }
    }
}

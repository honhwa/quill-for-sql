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

        /// <summary>Quill > Check for Updates.</summary>
        public static void CheckNow() => UpdateWindow.ShowChecking();

        /// <summary>The releases on GitHub (a worker thread). Throws with a readable message when GitHub cannot be reached.</summary>
        public static List<ReleaseInfo> FetchReleases()
        {
            EnsureTls12();
            var request = Request(Releases.ApiUrl);
            request.Accept = "application/vnd.github+json";
            request.Headers["X-GitHub-Api-Version"] = "2022-11-28";
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream() ?? Stream.Null, Encoding.UTF8))
                    return Releases.Parse(reader.ReadToEnd());
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse r)
            {
                if (r.StatusCode == HttpStatusCode.NotFound)
                    throw new UpdateException("GitHub has no public releases of Quill yet (the repository may still be private).", ex);
                if ((int)r.StatusCode == 403 || (int)r.StatusCode == 429)
                    throw new UpdateException("GitHub is turning away requests from this network for now. Try again in an hour.", ex);
                throw new UpdateException($"GitHub answered {(int)r.StatusCode} {r.StatusDescription}.", ex);
            }
        }

        /// <summary>
        /// Downloads the release's Setup to %LocalAppData%\Quill\updates (a worker thread), checks its size and
        /// SHA-256 against what GitHub lists, and returns its path. Earlier downloads there are removed.
        /// </summary>
        public static string Download(ReleaseInfo release, Action<long, long> progress, CancellationToken cancel)
        {
            EnsureTls12();
            string folder = Path.GetDirectoryName(UpdateState.DefaultPath);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "Quill-Setup-" + release.Version + ".exe");
            string part = path + ".part";
            var request = Request(release.SetupUrl);
            request.Accept = "application/octet-stream";
            using (var sha = SHA256.Create())
            {
                long total, read = 0;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var input = response.GetResponseStream() ?? Stream.Null)
                using (var output = File.Create(part))
                {
                    total = response.ContentLength > 0 ? response.ContentLength : release.SetupSize;
                    var buffer = new byte[81920];
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, n);
                        sha.TransformBlock(buffer, 0, n, null, 0);
                        read += n;
                        progress?.Invoke(read, total);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                }
                string hash = string.Concat(sha.Hash.Select(b => b.ToString("x2")));
                string problem = release.SetupSize > 0 && read != release.SetupSize ? $"the download is {read:N0} bytes, GitHub lists {release.SetupSize:N0}"
                    : release.SetupSha256 != null && hash != release.SetupSha256 ? "its SHA-256 does not match the one GitHub lists"
                    : null;
                if (problem != null)
                {
                    TryDelete(part);
                    throw new UpdateException("The download looks wrong (" + problem + "), so it was not run. Try again, or get Setup from the release page.");
                }
                Log.Write($"Updates: downloaded {release.Tag} ({read:N0} bytes, SHA-256 {hash}" + (release.SetupSha256 == null ? ", GitHub lists no SHA-256 to compare" : ", matches GitHub's") + ")");
            }
            TryDelete(path);
            File.Move(part, path);
            foreach (var old in Directory.GetFiles(folder, "Quill-Setup-*.exe*"))
                if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) TryDelete(old);
            return path;
        }

        /// <summary>Starts the downloaded Setup in update mode (it asks for admin rights). False when the UAC prompt was declined.</summary>
        public static bool StartSetup(string path)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(path, "/update") { UseShellExecute = true, Verb = "runas" }))
                {
                }
                Log.Write("Updates: started " + path + " /update");
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                Log.Write("Updates: Setup was not allowed to start (UAC declined)");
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

        public static string Describe(Exception ex)
        {
            if (ex is UpdateException) return ex.Message;
            if (ex is WebException web) return "GitHub could not be reached (" + web.Message + ").";
            return ex?.Message ?? "unknown error";
        }

        private static HttpWebRequest Request(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            // GitHub wants a User-Agent; nothing about the user goes in it.
            request.UserAgent = "Quill-SSMS/" + Installed;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = true;
            var proxy = WebRequest.DefaultWebProxy;
            if (proxy != null) proxy.Credentials = CredentialCache.DefaultCredentials;
            request.Proxy = proxy;
            return request;
        }

        /// <summary>Adds TLS 1.2 when the process pins older protocols; the system default (which has it) is left alone.</summary>
        private static void EnsureTls12()
        {
            var p = ServicePointManager.SecurityProtocol;
            if (p != SecurityProtocolType.SystemDefault && (p & SecurityProtocolType.Tls12) == 0)
                ServicePointManager.SecurityProtocol = p | SecurityProtocolType.Tls12;
        }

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

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                // Removed next time.
            }
        }
    }

    /// <summary>An update problem with a message meant for the user.</summary>
    internal sealed class UpdateException : Exception
    {
        public UpdateException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }
}

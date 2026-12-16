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

namespace Quill.Core.Updates
{
    /// <summary>
    /// Talks to GitHub for updates, from SSMS and from Quill Settings: lists the releases, downloads a release's
    /// Setup (checked against the size and SHA-256 GitHub lists) and starts it with /update. Nothing about the user
    /// is sent: the User-Agent names only the program and its version.
    /// </summary>
    public static class ReleaseClient
    {
        /// <summary>The releases on GitHub (call off the UI thread). Throws with a readable message when GitHub cannot be reached.</summary>
        public static List<ReleaseInfo> Fetch(string agent)
        {
            EnsureTls12();
            var request = Request(Releases.ApiUrl, agent);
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
        /// Downloads the release's Setup to %LocalAppData%\Quill\updates (call off the UI thread), checks its size and
        /// SHA-256 against what GitHub lists, and returns its path. Earlier downloads there are removed.
        /// </summary>
        public static string Download(ReleaseInfo release, string agent, Action<long, long> progress, CancellationToken cancel, Action<string> log = null)
        {
            EnsureTls12();
            string folder = Path.GetDirectoryName(UpdateState.DefaultPath);
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "Quill-Setup-" + release.Version + ".exe");
            string part = path + ".part";
            var request = Request(release.SetupUrl, agent);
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
                log?.Invoke($"Updates: downloaded {release.Tag} ({read:N0} bytes, SHA-256 {hash}" + (release.SetupSha256 == null ? ", GitHub lists no SHA-256 to compare" : ", matches GitHub's") + ")");
            }
            TryDelete(path);
            File.Move(part, path);
            foreach (var old in Directory.GetFiles(folder, "Quill-Setup-*.exe*"))
                if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) TryDelete(old);
            return path;
        }

        /// <summary>Starts the downloaded Setup in update mode (it asks for admin rights). False when the UAC prompt was declined.</summary>
        public static bool StartSetup(string path, Action<string> log = null, string ssmsFolder = null, bool reopen = false)
        {
            try
            {
                string arguments = SetupArguments(ssmsFolder, reopen);
                using (Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = true, Verb = "runas" }))
                {
                }
                log?.Invoke("Updates: started " + path + " " + arguments);
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                log?.Invoke("Updates: Setup was not allowed to start (UAC declined)");
                return false;
            }
        }

        /// <summary>
        /// "/update": Setup waits for SSMS to close, then updates. With <paramref name="ssmsFolder"/> (its Common7\IDE)
        /// it updates that SSMS alone and asks nothing, then closes; with <paramref name="reopen"/> it opens that SSMS
        /// again afterwards.
        /// </summary>
        public static string SetupArguments(string ssmsFolder, bool reopen)
        {
            string arguments = "/update";
            if (!string.IsNullOrEmpty(ssmsFolder)) arguments += " /ssms \"" + ssmsFolder.TrimEnd('\\') + "\"";
            if (reopen) arguments += " /reopen";
            return arguments;
        }

        /// <summary>A short key for an SSMS folder (state.txt keeps what each SSMS last ran).</summary>
        public static string FolderKey(string folder)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes((folder ?? "").TrimEnd('\\').ToLowerInvariant()));
                return BitConverter.ToString(hash, 0, 6).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>The downloaded Setup of <paramref name="version"/>, or null when it is not there.</summary>
        public static string Downloaded(Version version)
        {
            if (version == null) return null;
            string path = Path.Combine(Path.GetDirectoryName(UpdateState.DefaultPath), "Quill-Setup-" + Releases.Normalize(version) + ".exe");
            return File.Exists(path) ? path : null;
        }

        /// <summary>
        /// A downloaded Setup newer than <paramref name="installed"/> that never ran to the end (the PC restarted while
        /// it waited for SSMS, or admin rights were declined): the newest, or null. Downloads of what is installed, or
        /// older, are removed.
        /// </summary>
        public static PendingUpdate Pending(Version installed)
        {
            string folder = Path.GetDirectoryName(UpdateState.DefaultPath);
            if (!Directory.Exists(folder)) return null;
            PendingUpdate best = null;
            foreach (var file in Directory.GetFiles(folder, "Quill-Setup-*.exe"))
            {
                var version = Releases.Normalize(Releases.ParseVersion(Path.GetFileNameWithoutExtension(file).Substring("Quill-Setup-".Length)));
                if (version == null) continue;
                if (installed != null && version <= installed)
                {
                    TryDelete(file); // fails while that Setup still runs; removed next time
                    continue;
                }
                if (best == null || version > best.Version) best = new PendingUpdate { Version = version, Path = file };
            }
            return best;
        }

        /// <summary>True while a Quill Setup runs (one started by Update waits for SSMS to close).</summary>
        public static bool SetupRunning()
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.ProcessName.StartsWith("Quill-Setup", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception)
                    {
                        // Gone already.
                    }
                }
            }
            return false;
        }

        /// <summary>A failed check or download, said for the user.</summary>
        public static string Describe(Exception ex)
        {
            if (ex is UpdateException) return ex.Message;
            if (ex is WebException web) return "GitHub could not be reached (" + web.Message + ").";
            return ex?.Message ?? "unknown error";
        }

        private static HttpWebRequest Request(string url, string agent)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            // GitHub wants a User-Agent; nothing about the user goes in it.
            request.UserAgent = agent;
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
            if (p != 0 /* SystemDefault, not named in netstandard2.0 */ && (p & SecurityProtocolType.Tls12) == 0)
                ServicePointManager.SecurityProtocol = p | SecurityProtocolType.Tls12;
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

    /// <summary>A downloaded Setup waiting to be run.</summary>
    public sealed class PendingUpdate
    {
        public Version Version { get; set; }
        public string Path { get; set; }
    }

    /// <summary>An update problem with a message meant for the user.</summary>
    public sealed class UpdateException : Exception
    {
        public UpdateException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }
}

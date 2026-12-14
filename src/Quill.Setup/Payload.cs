using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Quill.Setup
{
    /// <summary>The files embedded in the setup exe: the SSMS extension folder and the VS Code package.</summary>
    internal static class Payload
    {
        private const string SsmsPrefix = "Payload/ssms/";
        /// <summary>The SSMS 21+ build (VS 2022 SDK), with its manifest already named extension.vsixmanifest.</summary>
        private const string Ssms21Prefix = "Payload/ssms21/";
        private const string VscodePrefix = "Payload/vscode/";

        /// <summary>The manifest in either build: the isolated-shell one for SSMS 17-20, the 2011 schema one for SSMS 21+.</summary>
        public const string Manifest = "extension.vsixmanifest";
        /// <summary>The SSMS 21+ manifest that the SSMS 17-20 layout still carries for install.ps1; not installed from there.</summary>
        public const string LegacyNewManifest = "ssms21.vsixmanifest.xml";

        private static readonly Assembly Self = typeof(Payload).Assembly;
        private static readonly string[] Names = Self.GetManifestResourceNames();

        public static string Version
        {
            get
            {
                var v = Self.GetName().Version;
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        public static string BuildTime =>
            Self.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildTime")?.Value;

        private static string PrefixFor(bool newShell) => newShell ? Ssms21Prefix : SsmsPrefix;

        /// <summary>
        /// File names of the SSMS extension folder: the SSMS 17-20 build (with both manifests) or, for SSMS 21+
        /// (<paramref name="newShell"/>), the build against the VS 2022 SDK.
        /// </summary>
        public static IReadOnlyList<string> SsmsFiles(bool newShell)
        {
            string prefix = PrefixFor(newShell);
            return Names.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Select(n => n.Substring(prefix.Length)).ToList();
        }

        public static byte[] ReadSsmsFile(string name, bool newShell) => Read(PrefixFor(newShell) + name);

        public static string VsixName => Names.FirstOrDefault(n => n.StartsWith(VscodePrefix, StringComparison.Ordinal))?.Substring(VscodePrefix.Length);

        public static bool HasVsix => VsixName != null;

        /// <summary>Writes the VS Code package to a temp file and returns its path.</summary>
        public static string ExtractVsix()
        {
            string dir = Path.Combine(Path.GetTempPath(), "QuillSetup");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, VsixName);
            File.WriteAllBytes(path, Read(VscodePrefix + VsixName));
            return path;
        }

        public static long SsmsSize => SsmsFiles(false).Sum(f => (long)ReadSsmsFile(f, false).Length) + SsmsFiles(true).Sum(f => (long)ReadSsmsFile(f, true).Length);

        /// <summary>Fingerprint of the Quill code shipped to SSMS, to tell whether an installed copy is this build.</summary>
        public static string SsmsFingerprint(bool newShell) => Fingerprint(name => ReadSsmsFile(name, newShell));

        /// <summary>The same fingerprint for an installed Extensions\Quill folder, or null when it has no Quill.</summary>
        public static string InstalledFingerprint(string folder) =>
            Fingerprint(name =>
            {
                string path = Path.Combine(folder, name);
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            });

        private static string Fingerprint(Func<string, byte[]> read)
        {
            using (var sha = SHA256.Create())
            {
                foreach (var name in new[] { "Quill.Ssms.dll", "Quill.Core.dll" })
                {
                    var bytes = read(name);
                    if (bytes == null) return null;
                    sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
                }
                // Also what changes without those two: the settings window and the package registration (auto-load).
                // A copy from before they existed reads as another build, so it is offered an update.
                foreach (var name in new[] { "QuillSettings.exe", "Quill.Ssms.pkgdef" })
                {
                    var bytes = read(name) ?? System.Text.Encoding.UTF8.GetBytes("missing:" + name);
                    sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }
        }

        // ---------------------------------------------------------------- personal extras (tools\collect-personal.ps1)

        private const string PersonalPrefix = "Personal/";

        /// <summary>Paths under artifacts\personal that were embedded, with forward slashes ("fonts/x.ttf").</summary>
        public static IReadOnlyList<string> PersonalFiles =>
            Names.Where(n => n.StartsWith(PersonalPrefix, StringComparison.Ordinal))
                .Select(n => n.Substring(PersonalPrefix.Length).Replace('\\', '/')).ToList();

        public static byte[] ReadPersonal(string path)
        {
            string name = Names.FirstOrDefault(n => n.StartsWith(PersonalPrefix, StringComparison.Ordinal)
                && string.Equals(n.Substring(PersonalPrefix.Length).Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));
            return name != null ? Read(name) : null;
        }

        public static string ReadPersonalText(string path)
        {
            var bytes = ReadPersonal(path);
            return bytes == null ? null : new UTF8Encoding(false).GetString(bytes).TrimStart('\uFEFF');
        }

        /// <summary>Writes a personal file to a temp file and returns its path.</summary>
        public static string ExtractPersonal(string path)
        {
            string dir = Path.Combine(Path.GetTempPath(), "QuillSetup");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, Path.GetFileName(path));
            File.WriteAllBytes(file, ReadPersonal(path));
            return file;
        }

        private static byte[] Read(string resource)
        {
            using (var s = Self.GetManifestResourceStream(resource))
            {
                if (s == null) throw new FileNotFoundException("Missing from the installer: " + resource);
                using (var m = new MemoryStream())
                {
                    s.CopyTo(m);
                    return m.ToArray();
                }
            }
        }
    }
}

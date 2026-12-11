using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

namespace Quill.Setup
{
    /// <summary>The files embedded in the setup exe: the SSMS extension folder and the VS Code package.</summary>
    internal static class Payload
    {
        private const string SsmsPrefix = "Payload/ssms/";
        private const string VscodePrefix = "Payload/vscode/";

        /// <summary>SSMS 17-20 manifest (isolated shell). Installed as extension.vsixmanifest.</summary>
        public const string OldManifest = "extension.vsixmanifest";
        /// <summary>SSMS 21+ manifest. Installed as extension.vsixmanifest.</summary>
        public const string NewManifest = "ssms21.vsixmanifest.xml";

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

        /// <summary>File names of the SSMS extension folder (both manifests included).</summary>
        public static IReadOnlyList<string> SsmsFiles =>
            Names.Where(n => n.StartsWith(SsmsPrefix, StringComparison.Ordinal)).Select(n => n.Substring(SsmsPrefix.Length)).ToList();

        public static byte[] ReadSsmsFile(string name) => Read(SsmsPrefix + name);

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

        public static long SsmsSize => SsmsFiles.Sum(f => (long)ReadSsmsFile(f).Length);

        /// <summary>Fingerprint of the Quill code shipped to SSMS, to tell whether an installed copy is this build.</summary>
        public static string SsmsFingerprint() => Fingerprint(name => ReadSsmsFile(name));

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
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }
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

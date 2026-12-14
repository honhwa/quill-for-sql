using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Quill.Setup
{
    internal enum QuillState { NotInstalled, ThisBuild, OtherBuild }

    internal enum SqlCompleteState { None, On, OffByQuill }

    /// <summary>Somewhere Quill can be installed: one SSMS, VS Code or Azure Data Studio.</summary>
    internal abstract class Target
    {
        public abstract string Title { get; }
        public abstract string Location { get; }
        public QuillState Quill { get; protected set; }
        public abstract void Refresh();
    }

    internal sealed class SsmsTarget : Target
    {
        /// <summary>Suffix Quill adds to SQL Complete's registration files to switch it off.</summary>
        public const string DisabledSuffix = ".quill-disabled";

        private static readonly Lazy<string> PayloadFingerprint = new Lazy<string>(() => Payload.SsmsFingerprint(false));
        private static readonly Lazy<string> PayloadFingerprint21 = new Lazy<string>(() => Payload.SsmsFingerprint(true));

        public SsmsTarget(int major, string ide, string instanceId = null)
        {
            Major = major;
            Ide = ide;
            InstanceId = instanceId;
        }

        /// <summary>The Visual Studio installer's instance id (SSMS 21+), or null.</summary>
        public string InstanceId { get; private set; }

        /// <summary>
        /// The per-user folder (%LocalAppData%\Microsoft\SSMS\22.0_&lt;instance id&gt;) holding settings.json and
        /// per-user extensions; SSMS 21+ only. Null when it cannot be told; the folder may not exist yet when
        /// SSMS was never started on this account.
        /// </summary>
        public string UserFolder
        {
            get
            {
                if (!NewShell) return null;
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\SSMS");
                if (InstanceId != null) return Path.Combine(root, $"{Major}.0_{InstanceId}");
                if (!Directory.Exists(root)) return null;
                var dirs = Directory.GetDirectories(root, Major + ".0_*");
                if (dirs.Length != 1) return null;
                InstanceId = Path.GetFileName(dirs[0]).Substring((Major + ".0_").Length);
                return dirs[0];
            }
        }

        /// <summary>The version of VsVim installed for this user in this SSMS, or null.</summary>
        public string VsVimVersion
        {
            get
            {
                string folder = UserFolder;
                if (folder == null) return null;
                string extensions = Path.Combine(folder, "Extensions");
                if (!Directory.Exists(extensions)) return null;
                foreach (var manifest in Directory.GetFiles(extensions, "extension.vsixmanifest", SearchOption.AllDirectories))
                {
                    try
                    {
                        var identity = XDocument.Load(manifest).Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
                        string id = (string)identity?.Attribute("Id") ?? "";
                        if (id.StartsWith("VsVim", StringComparison.OrdinalIgnoreCase)) return (string)identity.Attribute("Version");
                    }
                    catch (Exception)
                    {
                        // Not a manifest we can read: not VsVim's.
                    }
                }
                return null;
            }
        }

        public int Major { get; }

        /// <summary>The folder holding Ssms.exe.</summary>
        public string Ide { get; }

        public override string Title => "SQL Server Management Studio " + Major;
        public override string Location => Ide;
        public string Exe => Path.Combine(Ide, "Ssms.exe");
        public string ExtensionsFolder => Path.Combine(Ide, "Extensions");
        public string QuillFolder => Path.Combine(ExtensionsFolder, "Quill");

        /// <summary>SSMS 21 and later use the VS 2022 shell and need the newer manifest.</summary>
        public bool NewShell => Major >= 21;

        /// <summary>The product folder above Common7\IDE (SSMS 18+), which has its own Extensions folder.</summary>
        public string ProductRoot
        {
            get
            {
                var ide = new DirectoryInfo(Ide);
                if (ide.Name.Equals("IDE", StringComparison.OrdinalIgnoreCase) && ide.Parent != null
                    && ide.Parent.Name.Equals("Common7", StringComparison.OrdinalIgnoreCase))
                    return ide.Parent.Parent?.FullName;
                return null;
            }
        }

        /// <summary>Every Extensions folder SSMS reads: IDE\Extensions and, for SSMS 18+, the product's own.</summary>
        public IEnumerable<string> AllExtensionFolders
        {
            get
            {
                yield return ExtensionsFolder;
                if (ProductRoot != null) yield return Path.Combine(ProductRoot, "Extensions");
            }
        }

        public SqlCompleteState SqlComplete { get; private set; }

        /// <summary>SQL Complete's install folders (Extensions\Devart\SqlComplete), wherever they are.</summary>
        public List<string> SqlCompleteFolders { get; private set; } = new List<string>();

        public override void Refresh()
        {
            string fp = Directory.Exists(QuillFolder) ? Payload.InstalledFingerprint(QuillFolder) : null;
            Quill = fp == null ? QuillState.NotInstalled : fp == (NewShell ? PayloadFingerprint21 : PayloadFingerprint).Value ? QuillState.ThisBuild : QuillState.OtherBuild;

            SqlCompleteFolders = new List<string>();
            foreach (var ext in AllExtensionFolders)
            {
                string devart = Path.Combine(ext, "Devart");
                if (!Directory.Exists(devart)) continue;
                foreach (var dir in Directory.GetDirectories(devart))
                    if (Path.GetFileName(dir).IndexOf("SqlComplete", StringComparison.OrdinalIgnoreCase) >= 0) SqlCompleteFolders.Add(dir);
            }
            SqlComplete = SqlCompleteState.None;
            foreach (var dir in SqlCompleteFolders)
            {
                if (File.Exists(Path.Combine(dir, "extension.vsixmanifest"))) { SqlComplete = SqlCompleteState.On; break; }
                if (File.Exists(Path.Combine(dir, "extension.vsixmanifest" + DisabledSuffix))) SqlComplete = SqlCompleteState.OffByQuill;
            }
        }

        /// <summary>Finds every SSMS on this machine, the same way install.ps1 does.</summary>
        public static List<SsmsTarget> FindAll()
        {
            var found = new List<SsmsTarget>();
            void Add(int major, string ide, string instanceId = null)
            {
                if (string.IsNullOrEmpty(ide) || major <= 0) return;
                try
                {
                    ide = Path.GetFullPath(ide).TrimEnd('\\');
                    if (!File.Exists(Path.Combine(ide, "Ssms.exe"))) return;
                }
                catch (Exception)
                {
                    return;
                }
                if (found.Any(t => string.Equals(t.Ide, ide, StringComparison.OrdinalIgnoreCase))) return;
                found.Add(new SsmsTarget(major, ide, instanceId));
            }

            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (string.IsNullOrEmpty(pf86)) pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            // SSMS 17: VS 2015 isolated shell. SSMS 18-20: VS 2017 isolated shell. All 32-bit.
            Add(17, Path.Combine(pf86, @"Microsoft SQL Server\140\Tools\Binn\ManagementStudio"));
            for (int n = 18; n <= 20; n++)
                Add(n, Path.Combine(pf86, $@"Microsoft SQL Server Management Studio {n}\Common7\IDE"));

            // SSMS 21 and later register with the Visual Studio installer.
            foreach (var (major, ide, instanceId) in FromVswhere(Path.Combine(pf86, @"Microsoft Visual Studio\Installer\vswhere.exe")))
                Add(major, ide, instanceId);
            try
            {
                foreach (var root in Directory.GetDirectories(pf, "Microsoft SQL Server Management Studio *"))
                {
                    if (!int.TryParse(Path.GetFileName(root).Substring("Microsoft SQL Server Management Studio ".Length), out int major) || major < 21) continue;
                    foreach (var channel in Directory.GetDirectories(root))
                        Add(major, Path.Combine(channel, @"Common7\IDE"));
                }
            }
            catch (Exception)
            {
                // Program Files unreadable: the other searches still count.
            }

            foreach (var t in found) t.Refresh();
            return found.OrderBy(t => t.Major).ToList();
        }

        private static IEnumerable<(int, string, string)> FromVswhere(string vswhere)
        {
            var result = new List<(int, string, string)>();
            if (!File.Exists(vswhere)) return result;
            try
            {
                string xml = Run.Capture(vswhere, "-products * -prerelease -all -format xml", 15000, out _);
                if (string.IsNullOrWhiteSpace(xml)) return result;
                foreach (var i in XDocument.Parse(xml).Descendants("instance"))
                {
                    string productId = (string)i.Element("productId") ?? "";
                    string productPath = (string)i.Element("productPath") ?? "";
                    string displayName = (string)i.Element("displayName") ?? "";
                    string installationPath = (string)i.Element("installationPath") ?? "";
                    string version = (string)i.Element("installationVersion") ?? "";
                    bool ssms = productId.IndexOf("Ssms", StringComparison.OrdinalIgnoreCase) >= 0
                        || productPath.EndsWith(@"\Ssms.exe", StringComparison.OrdinalIgnoreCase)
                        || displayName.IndexOf("Management Studio", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!ssms) continue;
                    int.TryParse(version.Split('.')[0], out int major);
                    string ide = productPath.Length > 0 ? Path.GetDirectoryName(productPath)
                        : installationPath.Length > 0 ? Path.Combine(installationPath, @"Common7\IDE") : null;
                    string instanceId = (string)i.Element("instanceId");
                    result.Add((major, ide, string.IsNullOrEmpty(instanceId) ? null : instanceId));
                }
            }
            catch (Exception)
            {
                // vswhere missing or odd output: fall back to the fixed paths.
            }
            return result;
        }

        /// <summary>
        /// IDE folders of the SSMS instances running now. Contains "*" when a running SSMS could not be
        /// identified, which callers should treat as "any SSMS may be running".
        /// </summary>
        public static HashSet<string> RunningIdeFolders()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcessesByName("Ssms"))
            {
                try
                {
                    set.Add(Path.GetDirectoryName(p.MainModule.FileName).TrimEnd('\\'));
                }
                catch (Exception)
                {
                    set.Add("*");
                }
                finally
                {
                    p.Dispose();
                }
            }
            return set;
        }

        public bool IsRunning(HashSet<string> running) => running.Contains("*") || running.Contains(Ide);
    }

    /// <summary>VS Code or Azure Data Studio, which take the Quill .vsix through their command line.</summary>
    internal sealed class CodeTarget : Target
    {
        public const string ExtensionId = "local.quill-sql";

        private readonly string _title;

        private CodeTarget(string title, string cli, string extensionsFolder)
        {
            _title = title;
            Cli = cli;
            ExtensionsFolder = extensionsFolder;
        }

        public override string Title => _title;
        public override string Location => Cli;

        /// <summary>code.cmd or azuredatastudio.cmd.</summary>
        public string Cli { get; }

        public string ExtensionsFolder { get; }

        public string InstalledVersion { get; private set; }

        public override void Refresh()
        {
            InstalledVersion = null;
            if (Directory.Exists(ExtensionsFolder))
            {
                var dirs = Directory.GetDirectories(ExtensionsFolder, ExtensionId + "-*");
                var latest = dirs.Select(d => Path.GetFileName(d).Substring(ExtensionId.Length + 1)).OrderByDescending(v => v).FirstOrDefault();
                InstalledVersion = latest;
            }
            Quill = InstalledVersion == null ? QuillState.NotInstalled
                : InstalledVersion == Payload.Version ? QuillState.ThisBuild : QuillState.OtherBuild;
        }

        public static List<CodeTarget> FindAll()
        {
            var list = new List<CodeTarget>();
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            string code = FirstExisting(
                Path.Combine(local, @"Programs\Microsoft VS Code\bin\code.cmd"),
                Path.Combine(pf, @"Microsoft VS Code\bin\code.cmd"),
                Path.Combine(pf86, @"Microsoft VS Code\bin\code.cmd"));
            if (code != null) list.Add(new CodeTarget("Visual Studio Code", code, Path.Combine(home, @".vscode\extensions")));

            string ads = FirstExisting(
                Path.Combine(local, @"Programs\Azure Data Studio\bin\azuredatastudio.cmd"),
                Path.Combine(pf, @"Azure Data Studio\bin\azuredatastudio.cmd"),
                Path.Combine(pf86, @"Azure Data Studio\bin\azuredatastudio.cmd"));
            if (ads != null) list.Add(new CodeTarget("Azure Data Studio", ads, Path.Combine(home, @".azuredatastudio\extensions")));

            foreach (var t in list) t.Refresh();
            return list;
        }

        /// <summary>The VS Code extension runs its language server on .NET 8 or later.</summary>
        public static bool DotnetRuntimeFound()
        {
            string pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string shared = Path.Combine(pf, @"dotnet\shared\Microsoft.NETCore.App");
            if (!Directory.Exists(shared)) return false;
            return Directory.GetDirectories(shared).Any(d => int.TryParse(Path.GetFileName(d).Split('.')[0], out int major) && major >= 8);
        }

        private static string FirstExisting(params string[] paths) => paths.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }
}

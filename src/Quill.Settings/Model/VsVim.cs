using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Quill.Settings.Model
{
    /// <summary>
    /// Whether VsVim is installed for this account in an SSMS 21 or later: an extension.vsixmanifest whose Identity
    /// Id starts with VsVim under %LocalAppData%\Microsoft\SSMS\&lt;major&gt;.0_&lt;instance&gt;\Extensions, the folder
    /// SSMS installs extensions to (Setup's SsmsTarget.VsVimVersion looks in the same place). The Vim page shows
    /// only then: its options do nothing without VsVim.
    /// </summary>
    internal static class VsVim
    {
        public static bool Installed()
        {
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\SSMS");
                if (!Directory.Exists(root)) return false;
                foreach (var dir in Directory.GetDirectories(root, "*.0_*"))
                {
                    string extensions = Path.Combine(dir, "Extensions");
                    if (Directory.Exists(extensions) && Directory.EnumerateFiles(extensions, "extension.vsixmanifest", SearchOption.AllDirectories).Any(IsVsVim))
                        return true;
                }
            }
            catch (Exception)
            {
                // A folder we cannot read: as if VsVim were not there.
            }
            return false;
        }

        private static bool IsVsVim(string manifest)
        {
            try
            {
                var identity = XDocument.Load(manifest).Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
                return ((string)identity?.Attribute("Id") ?? "").StartsWith("VsVim", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TextManager.Interop;

namespace Quill.Ssms.Features
{
    /// <summary>
    /// Quill shows its own suggestion list and parameter tooltip, so SSMS's own ones ("Auto list members" and
    /// "Parameter information", Text Editor > Transact-SQL > General) would pop up next to them. The first
    /// time Quill runs in an SSMS install it switches those two off through the text manager, the same
    /// preferences the Options page writes (as SQL Complete did). Once per install: whoever turns them back
    /// on afterwards keeps them. completion.turnOffSsmsLists = false leaves them alone.
    /// </summary>
    internal static class SsmsListsOff
    {
        private const string MarkerFile = "ssms-lists-turned-off.txt";
        private static bool _done;

        public static void Run(IVsTextView adapter)
        {
            if (_done) return;
            _done = true;
            var settings = QuillHost.Engine.Settings.Completion;
            if (!settings.TurnOffSsmsLists || !settings.Enabled) return;

            string install = InstallKey();
            string marker = Path.Combine(QuillHost.Store.Directory, MarkerFile);
            var done = File.Exists(marker) ? File.ReadAllLines(marker) : new string[0];
            if (done.Contains(install, StringComparer.OrdinalIgnoreCase)) return;

            if (adapter.GetBuffer(out IVsTextLines lines) != 0 || lines == null) return;
            if (lines.GetLanguageServiceID(out Guid language) != 0 || language == Guid.Empty) return;
            var textManager = QuillHost.Services?.Get<IVsTextManager>(typeof(SVsTextManager));
            if (textManager == null) return;

            var prefs = new LANGPREFERENCES[1];
            prefs[0].guidLang = language;
            if (textManager.GetUserPreferences(null, null, prefs, null) != 0) return;
            bool members = prefs[0].fAutoListMembers != 0 && settings.AutoListMembers;
            bool parameters = prefs[0].fAutoListParams != 0 && settings.AutoParameterInfo;
            if (members || parameters)
            {
                if (members) prefs[0].fAutoListMembers = 0;
                if (parameters) prefs[0].fAutoListParams = 0;
                prefs[0].guidLang = language;
                int hr = textManager.SetUserPreferences(null, null, prefs, null);
                if (hr != 0)
                {
                    Log.Write($"Could not turn off SSMS's own lists (0x{hr:X8})");
                    return;
                }
                string what = members && parameters ? "Auto list members and Parameter information"
                    : members ? "Auto list members" : "Parameter information";
                Log.Write($"Turned off SSMS's own {what} for {install} (language service {language})");
                QuillHost.SetStatus($"Quill turned off SSMS's own {what} (Tools > Options > Text Editor > Transact-SQL > General)");
            }
            Directory.CreateDirectory(QuillHost.Store.Directory);
            File.AppendAllLines(marker, new[] { install });
        }

        /// <summary>The SSMS install this runs in: the folder of Ssms.exe.</summary>
        private static string InstallKey()
        {
            using (var p = Process.GetCurrentProcess())
                return Path.GetDirectoryName(p.MainModule.FileName);
        }
    }
}

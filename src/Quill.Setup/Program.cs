using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Quill.Setup
{
    internal static class Program
    {
        /// <summary>
        /// Quill Setup. With no arguments it opens ready to install; "/uninstall" (what the Installed apps entry
        /// of Setup 0.2.0 and earlier runs) opens ready to remove Quill from everywhere it is installed; "/update"
        /// (Quill's Update in SSMS) waits for SSMS to close, then updates Quill wherever it is installed.
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            bool uninstall = args.Any(a => a.TrimStart('/', '-').Equals("uninstall", StringComparison.OrdinalIgnoreCase));
            bool update = args.Any(a => a.TrimStart('/', '-').Equals("update", StringComparison.OrdinalIgnoreCase));

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Fail(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Fail(e.ExceptionObject as Exception);

            using (new Mutex(true, @"Global\QuillSetup", out bool first))
            {
                if (!first)
                {
                    MessageBox.Show("Quill Setup is already running.", "Quill Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }
                Application.Run(new MainForm(uninstall, update));
            }
            if (Installer.DeleteInstallFolderOnExit) Installer.ScheduleInstallFolderDeletion();
            return 0;
        }

        private static void Fail(Exception ex)
        {
            Installer.AppendLog("Unexpected error: " + ex);
            MessageBox.Show("Quill Setup hit an unexpected error:\r\n\r\n" + ex?.Message + "\r\n\r\nDetails are in " + Installer.LogFile,
                "Quill Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

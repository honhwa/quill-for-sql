using System;
using System.Windows.Threading;
using Quill.Ssms.Interop;

namespace Quill.Ssms
{
    /// <summary>
    /// Starts Quill's always-on features when SSMS starts, not only when the first SQL editor opens: opening a
    /// query window when Object Explorer connects, the dark Object Explorer tree, captions and tab colors.
    /// SSMS 17-20 auto-load <see cref="QuillPackage"/> (Autoload.Ssms17.pkgdef); SSMS 21+ block synchronous
    /// auto-load, so there a small MPF AsyncPackage (QuillLoader, Autoload.Ssms21.pkgdef) loads in the
    /// background and calls this. Safe to call more than once.
    /// </summary>
    internal static class QuillStartup
    {
        private static bool _scheduled;

        public static void Start(ServiceSource services)
        {
            try
            {
                if (services != null && QuillHost.Services == null) QuillHost.OfferServices(services, fromPackage: false);
                QuillHost.EnsureInitialized();
                if (_scheduled) return;
                _scheduled = true;
                // Now, not when idle: SSMS shows its startup Connect dialog on its first idle moment.
                Features.ObjectExplorer.MyServers.SkipSsmsStartupDialog();
                // Once the shell is idle: Object Explorer and the main window exist by then.
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    try
                    {
                        Log.Write("Quill started with SSMS");
                        Features.FeatureHub.StartGlobal();
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Quill startup (features)", ex);
                    }
                }));
            }
            catch (Exception ex)
            {
                Log.Error("Quill startup", ex);
            }
        }
    }
}

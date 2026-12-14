#if SSMS21
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.Shell;
using Quill.Ssms.Interop;
using Task = System.Threading.Tasks.Task;

namespace Quill.Ssms
{
    /// <summary>
    /// SSMS 21+ only: an MPF AsyncPackage that auto-loads in the background when SSMS starts (registered in
    /// Autoload.Ssms21.pkgdef) and starts Quill (<see cref="QuillStartup"/>). QuillPackage itself stays free of
    /// MPF, whose assembly names differ across SSMS 17-20; SSMS 21 and 22 both ship Shell.15.0.
    /// </summary>
    [Guid(GuidString)]
    public sealed class QuillLoader : AsyncPackage
    {
        public const string GuidString = "731eb71a-eecd-42a8-8863-faee6fc9125f";

        public QuillLoader()
        {
            AssemblyResolver.Register();
        }

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            QuillStartup.Start(ServiceSource.FromManaged(this));
        }
    }
}
#endif

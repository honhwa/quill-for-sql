using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.OLE.Interop;
using OleServiceProvider = Microsoft.VisualStudio.OLE.Interop.IServiceProvider;

namespace Quill.Ssms.Interop
{
    /// <summary>
    /// A way to reach shell services without MPF. Wraps either the OLE service provider the shell gives the
    /// package (IVsPackage.SetSite) or one found on a text view adapter (IObjectWithSite / System.IServiceProvider).
    /// </summary>
    internal sealed class ServiceSource
    {
        private readonly OleServiceProvider _ole;
        private readonly System.IServiceProvider _managed;

        private ServiceSource(OleServiceProvider ole, System.IServiceProvider managed)
        {
            _ole = ole;
            _managed = managed;
        }

        public static ServiceSource FromOle(OleServiceProvider sp) => sp == null ? null : new ServiceSource(sp, null);

        /// <summary>A managed service provider, such as an MPF package (the SSMS 21+ startup loader).</summary>
        public static ServiceSource FromManaged(System.IServiceProvider sp) => sp == null ? null : new ServiceSource(null, sp);

        /// <summary>The service provider an editor object (view or buffer adapter) was sited with, if any.</summary>
        public static ServiceSource FromSitedObject(object o)
        {
            if (o == null) return null;
            try
            {
                if (o is IObjectWithSite ows)
                {
                    var iid = typeof(OleServiceProvider).GUID;
                    ows.GetSite(ref iid, out IntPtr punk);
                    if (punk != IntPtr.Zero)
                    {
                        try
                        {
                            if (Marshal.GetObjectForIUnknown(punk) is OleServiceProvider sp) return new ServiceSource(sp, null);
                        }
                        finally
                        {
                            Marshal.Release(punk);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("IObjectWithSite.GetSite failed: " + ex.Message);
            }
            // The editor's view adapter derives from MPF's WindowPane, which is a System.IServiceProvider.
            if (o is System.IServiceProvider managed) return new ServiceSource(null, managed);
            return null;
        }

        /// <summary>Gets a service by its S* type (e.g. typeof(SVsStatusbar)) and casts it to the interface.</summary>
        public T Get<T>(Type serviceType) where T : class
        {
            try
            {
                if (_ole != null)
                {
                    var service = serviceType.GUID;
                    var iid = Guids.IUnknown;
                    IntPtr punk = IntPtr.Zero;
                    try
                    {
                        int hr = _ole.QueryService(ref service, ref iid, out punk);
                        if (hr < 0 || punk == IntPtr.Zero) return null;
                        return Marshal.GetObjectForIUnknown(punk) as T;
                    }
                    finally
                    {
                        if (punk != IntPtr.Zero) Marshal.Release(punk);
                    }
                }
                return _managed?.GetService(serviceType) as T;
            }
            catch (Exception ex)
            {
                Log.Write($"QueryService {serviceType.Name} failed: {ex.Message}");
                return null;
            }
        }
    }
}

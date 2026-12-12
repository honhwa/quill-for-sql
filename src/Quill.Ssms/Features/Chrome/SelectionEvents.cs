using System;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>IVsMonitorSelection sink: reports when the active document window changes (SEID_DocumentFrame).</summary>
    internal sealed class SelectionEvents : IVsSelectionEvents
    {
        /// <summary>VSConstants.VSSELELEMID.SEID_DocumentFrame.</summary>
        public const uint DocumentFrame = 2;

        private readonly Action _documentChanged;

        public SelectionEvents(Action documentChanged)
        {
            _documentChanged = documentChanged;
        }

        public int OnSelectionChanged(IVsHierarchy pHierOld, uint itemidOld, IVsMultiItemSelect pMISOld, ISelectionContainer pSCOld,
            IVsHierarchy pHierNew, uint itemidNew, IVsMultiItemSelect pMISNew, ISelectionContainer pSCNew) => HResult.S_OK;

        public int OnElementValueChanged(uint elementid, object varValueOld, object varValueNew)
        {
            if (elementid == DocumentFrame)
            {
                try
                {
                    _documentChanged();
                }
                catch (Exception ex)
                {
                    Log.Error("Chrome: active document changed", ex);
                }
            }
            return HResult.S_OK;
        }

        public int OnCmdUIContextChanged(uint dwCmdUICookie, int fActive) => HResult.S_OK;
    }
}

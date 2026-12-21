using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// A window's document, to read and set its unsaved state (IVsPersistDocData2.IsDocDataDirty / SetDocDataDirty).
    /// A window's document (its frame's DocData, the editor's text buffer) is a .NET object in every SSMS, so it is not
    /// an instance of Quill's own IVsPersistDocData2 declaration: this calls the shell's interface it does implement,
    /// by reflection (and Quill's declaration only for a COM object).
    /// </summary>
    internal sealed class DocDirtyState
    {
        private readonly object _doc;
        private readonly IVsPersistDocData2 _com;
        private readonly MethodInfo _isDirty, _setDirty;

        private DocDirtyState(object doc, IVsPersistDocData2 com, MethodInfo isDirty, MethodInfo setDirty)
        {
            _doc = doc;
            _com = com;
            _isDirty = isDirty;
            _setDirty = setDirty;
        }

        public static DocDirtyState For(TabState state)
        {
            var frame = state.Window.Frame;
            var doc = frame == null ? null : FrameProps.Get(frame, FrameProps.DocData);
            if (doc == null) return null;
            if (Marshal.IsComObject(doc)) return doc is IVsPersistDocData2 com ? new DocDirtyState(doc, com, null, null) : null;
            // The shell's own IVsPersistDocData2 (Microsoft.VisualStudio.Shell.Interop.8.0), as the object implements it.
            var api = doc.GetType().GetInterfaces().FirstOrDefault(i => i.Name == "IVsPersistDocData2");
            var isDirty = api?.GetMethod("IsDocDataDirty");
            var setDirty = api?.GetMethod("SetDocDataDirty");
            if (isDirty == null || setDirty == null)
            {
                QuillHost.LogOnce("tabs-docdata", "Tabs: a query window's document (" + doc.GetType().FullName + ") has no IVsPersistDocData2; SSMS will ask to save it");
                return null;
            }
            return new DocDirtyState(doc, null, isDirty, setDirty);
        }

        public bool? IsDirty()
        {
            try
            {
                if (_com != null) return _com.IsDocDataDirty(out int dirty) >= 0 ? dirty != 0 : (bool?)null;
                var args = new object[] { 0 };
                return _isDirty.Invoke(_doc, args) is int hr && hr >= 0 ? Convert.ToInt32(args[0]) != 0 : (bool?)null;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("tabs-docdata-dirty", "Tabs: reading a query window's unsaved state: " + (ex.InnerException ?? ex).Message);
                return null;
            }
        }

        public bool SetDirty(bool dirty)
        {
            try
            {
                if (_com != null) return _com.SetDocDataDirty(dirty ? 1 : 0) >= 0;
                return _setDirty.Invoke(_doc, new object[] { dirty ? 1 : 0 }) is int hr && hr >= 0;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("tabs-docdata-set", "Tabs: marking a query window saved: " + (ex.InnerException ?? ex).Message);
                return false;
            }
        }
    }
}

using System;
using System.IO;
using Microsoft.VisualStudio.Shell.Interop;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// Window frame properties used for captions (__VSFPROPID values). A document frame's title is
    /// (OverrideCaption, else OwnerCaption with %1/%2/%3 expanded) + EditorCaption; SSMS's query editor sets
    /// OwnerCaption "%2" (the file name) and EditorCaption " - SERVER.db (login (spid))" every time the
    /// connection, database or execution state changes (ScriptEditorControl.UpdateWindowCaption).
    /// OverrideCaption (VS 2012+) is never touched by SSMS, which is why Quill puts its caption there.
    /// </summary>
    internal static class FrameProps
    {
        public const int DocView = -3001;          // VSFPROPID_DocView
        public const int OwnerCaption = -4001;     // VSFPROPID_OwnerCaption
        public const int EditorCaption = -4002;    // VSFPROPID_EditorCaption
        public const int MkDocument = -4003;       // VSFPROPID_pszMkDocument
        public const int DocData = -4004;          // VSFPROPID_DocData
        public const int Hierarchy = -4005;        // VSFPROPID_Hierarchy
        public const int ItemId = -4006;           // VSFPROPID_ItemID
        public const int OverrideCaption = -5023;  // VSFPROPID5.VSFPROPID_OverrideCaption
        public const int OverrideToolTip = -5024;  // VSFPROPID5.VSFPROPID_OverrideToolTip (null reverts)
        private const int HierarchyName = -2012;   // VSHPROPID_Name

        public static object Get(IVsWindowFrame frame, int id)
        {
            if (frame == null) return null;
            try
            {
                return frame.GetProperty(id, out object value) >= 0 ? value : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string GetString(IVsWindowFrame frame, int id) => Get(frame, id) as string;

        public static bool Set(IVsWindowFrame frame, int id, object value) => frame != null && frame.SetProperty(id, value) >= 0;

        /// <summary>The name SSMS shows for the document (the hierarchy item name, such as SQLQuery1.sql).</summary>
        public static string FileName(IVsWindowFrame frame)
        {
            try
            {
                if (Get(frame, Hierarchy) is IVsHierarchy hierarchy && Get(frame, ItemId) is object id)
                {
                    uint item = id is int i ? unchecked((uint)i) : Convert.ToUInt32(id);
                    if (hierarchy.GetProperty(item, HierarchyName, out object name) >= 0 && name is string s && s.Length > 0) return s;
                }
            }
            catch (Exception)
            {
                // fall back to the moniker
            }
            var moniker = GetString(frame, MkDocument);
            return string.IsNullOrEmpty(moniker) ? "" : SafeFileName(moniker);
        }

        public static string SafeFileName(string path)
        {
            try
            {
                return Path.GetFileName(path);
            }
            catch (ArgumentException)
            {
                return path;
            }
        }

        /// <summary>Unsaved changes, from the shell's WindowFrame (DocumentIsDirty); false when unknown.</summary>
        public static bool IsDirty(IVsWindowFrame frame) => Reflect.Get(frame, "DocumentIsDirty") is bool b && b;

        /// <summary>The shell's view model for the frame (WindowFrame.FrameView): the DataContext of its document tab.</summary>
        public static object FrameView(IVsWindowFrame frame) => Reflect.Get(frame, "FrameView");
    }
}

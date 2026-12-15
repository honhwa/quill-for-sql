using System;
using System.Runtime.InteropServices;

namespace Quill.Ssms.Interop
{
    /// <summary>
    /// The shell's IVsPersistDocData2 (Microsoft.VisualStudio.Shell.Interop.8.0, which Quill does not reference: it
    /// builds against the 7.1 interop assemblies). Declared whole, IVsPersistDocData's methods first, so the vtable
    /// lines up; only IsDocDataDirty and SetDocDataDirty are called. A query window's text buffer implements it.
    /// </summary>
    [ComImport]
    [Guid("9D71890D-090C-4B67-80C3-4CB55C600B60")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IVsPersistDocData2
    {
        [PreserveSig] int GetGuidEditorType(out Guid pClassID);
        [PreserveSig] int IsDocDataDirty(out int pfDirty);
        [PreserveSig] int SetUntitledDocPath([MarshalAs(UnmanagedType.LPWStr)] string pszDocDataPath);
        [PreserveSig] int LoadDocData([MarshalAs(UnmanagedType.LPWStr)] string pszMkDocument);
        [PreserveSig] int SaveDocData(uint dwSave, [MarshalAs(UnmanagedType.BStr)] out string pbstrMkDocumentNew, out int pfSaveCanceled);
        [PreserveSig] int Close();
        [PreserveSig] int OnRegisterDocData(uint docCookie, IntPtr pHierNew, uint itemidNew);
        [PreserveSig] int RenameDocData(uint grfAttribs, IntPtr pHierNew, uint itemidNew, [MarshalAs(UnmanagedType.LPWStr)] string pszMkDocumentNew);
        [PreserveSig] int IsDocDataReloadable(out int pfReloadable);
        [PreserveSig] int ReloadDocData(uint grfFlags);
        [PreserveSig] int SetDocDataDirty(int fDirty);
        [PreserveSig] int IsDocDataReadOnly(out int pfReadOnly);
        [PreserveSig] int SetDocDataReadOnly(int fReadOnly);
    }
}

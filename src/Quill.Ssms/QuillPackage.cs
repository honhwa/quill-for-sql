using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Quill.Core.Settings;
using Quill.Ssms.Interop;
using OleServiceProvider = Microsoft.VisualStudio.OLE.Interop.IServiceProvider;

namespace Quill.Ssms
{
    /// <summary>
    /// The VS package, implemented directly on IVsPackage/IOleCommandTarget (no MPF, whose assembly names change
    /// with every VS version). Registered by Quill.Ssms.pkgdef; owns the commands in Quill.vsct. Not auto-loaded:
    /// the shell loads it the first time a Quill command runs (VS 2022-based SSMS blocks synchronous auto-load,
    /// and the editor integration lives in the MEF part, which loads with the editor anyway).
    /// </summary>
    [ComVisible(true)]
    [Guid(Guids.PackageString)]
    public sealed class QuillPackage : IVsPackage, IOleCommandTarget
    {
        public QuillPackage()
        {
            AssemblyResolver.Register();
        }

        public int SetSite(OleServiceProvider psp)
        {
            try
            {
                QuillHost.OfferServices(ServiceSource.FromOle(psp), fromPackage: true);
                QuillHost.EnsureInitialized();
                Log.Write("QuillPackage loaded");
                // SSMS 17-20 auto-load the package when SSMS starts (Autoload.Ssms17.pkgdef).
                QuillStartup.Start(null);
            }
            catch (Exception ex)
            {
                Log.Error("QuillPackage.SetSite", ex);
            }
            return HResult.S_OK;
        }

        public int QueryClose(out int pfCanClose)
        {
            pfCanClose = 1;
            return HResult.S_OK;
        }

        public int Close()
        {
            QuillHost.Shutdown();
            return HResult.S_OK;
        }

        public int GetAutomationObject(string pszPropName, out object ppDisp)
        {
            ppDisp = null;
            return HResult.E_NOTIMPL;
        }

        public int CreateTool(ref Guid rguidPersistenceSlot) => HResult.E_NOTIMPL;

        public int ResetDefaults(uint grfFlags) => HResult.S_OK;

        public int GetPropertyPage(ref Guid rguidPage, VSPROPSHEETPAGE[] ppage) => HResult.E_NOTIMPL;

        // ------------------------------------------------------------------ commands

        public int QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText) =>
            QueryStatusCommands(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);

        /// <summary>
        /// The state of Quill's commands, for the package and for the SQL editor's command filter. SSMS 21+ loads the
        /// package only when a Quill command first runs; until then menus show each command's state from Quill.vsct
        /// (Paste as INSERT hidden, New Snippet from Selection disabled) unless the editor's filter answers.
        /// </summary>
        internal static int QueryStatusCommands(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
        {
            if (pguidCmdGroup != Guids.CmdSet) return HResult.OLECMDERR_E_UNKNOWNGROUP;
            for (int i = 0; i < cCmds && i < prgCmds.Length; i++)
            {
                if (Features.ObjectExplorer.MyServers.IsCommand(prgCmds[i].cmdID))
                {
                    try
                    {
                        int hr = Features.ObjectExplorer.MyServers.QueryStatus(prgCmds[i].cmdID, ref prgCmds[i].cmdf, pCmdText);
                        if (hr != HResult.S_OK) return hr;
                    }
                    catch (Exception ex)
                    {
                        Log.Error("My Servers: menu status", ex);
                        return HResult.OLECMDERR_E_NOTSUPPORTED;
                    }
                    continue;
                }
                if (!IsQuillCommand(prgCmds[i].cmdID)) return HResult.OLECMDERR_E_NOTSUPPORTED;
                prgCmds[i].cmdf = OleCmdFlags.Supported | OleCmdFlags.Enabled;
                if (IsTabNameCommand(prgCmds[i].cmdID)) prgCmds[i].cmdf = TabNameStatus(prgCmds[i].cmdID);
                if (prgCmds[i].cmdID == QuillCmd.NewSnippetFromSelection && !Features.Snippets.SnippetCommands.HasSelection())
                    prgCmds[i].cmdf = OleCmdFlags.Supported;
                if (prgCmds[i].cmdID == QuillCmd.PasteAsInsert && !Features.Paste.PasteAsInsertCommands.CanPaste())
                    prgCmds[i].cmdf = OleCmdFlags.Supported | OleCmdFlags.Invisible;
                if (prgCmds[i].cmdID == QuillCmd.ScriptCreate) Features.Search.ScriptObjectCommand.Status(ref prgCmds[i].cmdf, pCmdText);
                if (prgCmds[i].cmdID == QuillCmd.ShowInObjectExplorer) Features.Search.ScriptObjectCommand.ShowStatus(ref prgCmds[i].cmdf);
            }
            return HResult.S_OK;
        }

        public int Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
        {
            if (pguidCmdGroup != Guids.CmdSet) return HResult.OLECMDERR_E_UNKNOWNGROUP;
            bool myServers = Features.ObjectExplorer.MyServers.IsCommand(nCmdID);
            if (!IsQuillCommand(nCmdID) && !myServers) return HResult.OLECMDERR_E_NOTSUPPORTED;
            if (OleCmdExecOpt.IsQueryParameterList(nCmdexecopt)) return HResult.S_OK;
            try
            {
                if (myServers)
                {
                    Features.ObjectExplorer.MyServers.Exec(nCmdID);
                    return HResult.S_OK;
                }
                switch (nCmdID)
                {
                    case QuillCmd.FormatDocument:
                        RunStandardCommand(Std2KCmd.FormatDocument);
                        break;
                    case QuillCmd.FormatSelection:
                        RunStandardCommand(Std2KCmd.FormatSelection);
                        break;
                    case QuillCmd.FormatStatement:
                        FormatCurrentStatement();
                        break;
                    case QuillCmd.OpenSettings:
                        OpenDocument(QuillHost.Store.EnsureSettingsFile());
                        break;
                    case QuillCmd.OpenProfile:
                        OpenDocument(EnsureActiveProfileFile());
                        break;
                    case QuillCmd.ReloadSettings:
                        QuillHost.Reload(manual: true);
                        break;
                    case QuillCmd.RefreshSuggestions:
                        CodeCompletion.MetadataService.Clear();
                        // SSMS's own IntelliSense too (its red squiggles), as Refresh Local Cache does.
                        bool ssms = CodeCompletion.LocalCacheLink.RefreshSsms();
                        QuillHost.SetStatus(ssms ? "Quill: suggestions and SSMS's IntelliSense will reload from the database"
                            : "Quill: suggestions will reload from the database on next use");
                        Log.Write("Completion: metadata cache cleared (Refresh Suggestions" + (ssms ? ", and SSMS's Refresh Local Cache)" : ")"));
                        break;
                    case QuillCmd.ExecutionHistory:
                        Features.History.HistoryCommands.ShowHistory();
                        break;
                    case QuillCmd.FindInDatabase:
                        Features.Search.SearchCommands.Open();
                        break;
                    case QuillCmd.CompareSchemas:
                        Features.Compare.CompareCommands.Open();
                        break;
                    case QuillCmd.ShowInObjectExplorer:
                        Features.Search.ScriptObjectCommand.Show();
                        break;
                    case QuillCmd.ScriptCreate:
                        Features.Search.ScriptObjectCommand.Run();
                        break;
                    case QuillCmd.GenerateCrud:
                        Features.Crud.CrudCommands.Generate();
                        break;
                    case QuillCmd.OpenSnippets:
                        Features.Snippets.SnippetCommands.OpenSnippets();
                        break;
                    case QuillCmd.NewSnippetFromSelection:
                        Features.Snippets.SnippetCommands.NewFromSelection();
                        break;
                    case QuillCmd.CheckForUpdates:
                        Features.Updates.UpdateFeature.CheckNow();
                        break;
                    case QuillCmd.About:
                        Features.Updates.UpdateWindow.ShowAbout();
                        break;
                    case QuillCmd.PasteAsInsert:
                        Features.Paste.PasteAsInsertCommands.Paste();
                        break;
                    case QuillCmd.CopyResultsAsCsv:
                        Features.ResultGrid.ResultGridCommands.CopyAsCsv();
                        break;
                    case Features.SettingsWindow.CommandId:
                        Features.SettingsWindow.Open();
                        break;
                    case QuillCmd.TabList:
                        Features.Tabs.TabListWindow.ShowOrActivate();
                        break;
                    case QuillCmd.ReopenClosedTab:
                        Features.Tabs.TabsFeature.ReopenLastClosed();
                        break;
                    case QuillCmd.RenameTab:
                    case QuillCmd.KeepTabName:
                    case QuillCmd.AutomaticTabName:
                    case QuillCmd.SsmsTabName:
                        TabNameCommand(nCmdID);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"command 0x{nCmdID:X4}", ex);
                QuillHost.SetStatus("Quill: " + ex.Message);
            }
            return HResult.S_OK;
        }

        private static bool IsQuillCommand(uint id) =>
            id == QuillCmd.FormatDocument || id == QuillCmd.FormatSelection || id == QuillCmd.FormatStatement ||
            id == QuillCmd.OpenSettings || id == QuillCmd.OpenProfile || id == QuillCmd.ReloadSettings ||
            id == QuillCmd.RefreshSuggestions || id == QuillCmd.ExecutionHistory || id == QuillCmd.GenerateCrud ||
            id == QuillCmd.OpenSnippets || id == QuillCmd.CopyResultsAsCsv || id == Features.SettingsWindow.CommandId ||
            id == QuillCmd.TabList || id == QuillCmd.ReopenClosedTab || id == QuillCmd.NewSnippetFromSelection || id == QuillCmd.CheckForUpdates || id == QuillCmd.About ||
            id == QuillCmd.PasteAsInsert || id == QuillCmd.FindInDatabase || id == QuillCmd.ScriptCreate || id == QuillCmd.ShowInObjectExplorer || id == QuillCmd.CompareSchemas || IsTabNameCommand(id);

        private static bool IsTabNameCommand(uint id) =>
            id == QuillCmd.RenameTab || id == QuillCmd.KeepTabName || id == QuillCmd.AutomaticTabName || id == QuillCmd.SsmsTabName;

        /// <summary>The tab context menu's name commands: shown on query windows only; Keep Tab Name checked when kept.</summary>
        private static uint TabNameStatus(uint id)
        {
            var state = Features.Tabs.TabsFeature.ContextState();
            if (state == null) return OleCmdFlags.Supported | OleCmdFlags.Invisible;
            uint flags = OleCmdFlags.Supported | OleCmdFlags.Enabled;
            bool smart = Features.Tabs.TabsFeature.Settings.SmartNames;
            switch (id)
            {
                case QuillCmd.KeepTabName:
                    if (state.Locked && state.Record.CustomName.Length > 0) flags |= OleCmdFlags.Latched;
                    if (!smart && !state.Locked) flags = OleCmdFlags.Supported | OleCmdFlags.Invisible;
                    break;
                case QuillCmd.AutomaticTabName:
                    if (!smart || !Features.Tabs.TabsFeature.IsUntitled(state.Window)) flags = OleCmdFlags.Supported | OleCmdFlags.Invisible;
                    else if (!state.Locked) flags |= OleCmdFlags.Latched;
                    break;
                case QuillCmd.SsmsTabName:
                    if (state.Record.CustomName == "" || (!state.Locked && state.AutoName == null)) flags |= OleCmdFlags.Latched;
                    break;
#if SSMS21
                case QuillCmd.RenameTab:
                    // SSMS 21 and 22 have their own Rename Tab for unsaved windows (and it opens Quill's): one is enough.
                    if (Features.Tabs.TabsFeature.IsUntitled(state.Window)) flags = OleCmdFlags.Supported | OleCmdFlags.Invisible;
                    break;
#endif
            }
            return flags;
        }

        private static void TabNameCommand(uint id)
        {
            var state = Features.Tabs.TabsFeature.ContextState();
            if (state == null)
            {
                QuillHost.SetStatus("Quill: tab names are for query windows");
                return;
            }
            switch (id)
            {
                case QuillCmd.RenameTab:
                    Features.Tabs.TabsFeature.AskRename(state);
                    break;
                case QuillCmd.KeepTabName:
                    Features.Tabs.TabsFeature.ToggleLock(state);
                    break;
                case QuillCmd.AutomaticTabName:
                    Features.Tabs.TabsFeature.Unlock(state);
                    break;
                case QuillCmd.SsmsTabName:
                    Features.Tabs.TabsFeature.UseSsmsName(state);
                    break;
            }
        }

        /// <summary>
        /// Runs Edit.FormatDocument / Edit.FormatSelection on the active editor through its command chain, exactly
        /// as the keyboard shortcut would (Quill's filter handles it in SQL editors).
        /// </summary>
        private static void RunStandardCommand(uint std2KCommand)
        {
            var adapter = GetActiveTextView();
            if (adapter == null)
            {
                QuillHost.SetStatus("Quill: no active editor");
                return;
            }
            if (adapter is IOleCommandTarget target)
            {
                var group = Guids.VSStd2K;
                int hr = target.Exec(ref group, std2KCommand, 0, IntPtr.Zero, IntPtr.Zero);
                if (hr >= 0) return;
                Log.Write($"Standard command {std2KCommand} on the active view returned 0x{hr:X8}");
            }
            // Fall back to calling the filter directly if the view is one of ours.
            var filter = GetFilter(adapter);
            if (filter == null)
            {
                QuillHost.SetStatus("Quill: the active editor is not a SQL editor");
                return;
            }
            if (std2KCommand == Std2KCmd.FormatDocument) EditorFormatter.FormatDocument(filter.View, filter.File);
            else EditorFormatter.FormatSelection(filter.View, filter.File);
        }

        private static void FormatCurrentStatement()
        {
            var filter = GetFilter(GetActiveTextView());
            if (filter == null)
            {
                QuillHost.SetStatus("Quill: the active editor is not a SQL editor");
                return;
            }
            EditorFormatter.FormatStatement(filter.View, filter.File);
        }

        internal static IVsTextView GetActiveTextView()
        {
            var textManager = QuillHost.Services?.Get<IVsTextManager>(typeof(SVsTextManager));
            if (textManager == null) return null;
            if (textManager.GetActiveView(1, null, out IVsTextView view) >= 0 && view != null) return view;
            if (textManager.GetActiveView(0, null, out view) >= 0 && view != null) return view;
            return null;
        }

        internal static SqlCommandFilter GetFilter(IVsTextView adapter)
        {
            if (adapter == null) return null;
            IWpfTextView view = null;
            try
            {
                view = QuillHost.AdaptersFactory?.GetWpfTextView(adapter);
                if (view == null && adapter is IVsUserData userData)
                {
                    var key = Guids.WpfTextViewHost;
                    if (userData.GetData(ref key, out object host) >= 0 && host is IWpfTextViewHost wpfHost) view = wpfHost.TextView;
                }
            }
            catch (Exception ex)
            {
                Log.Error("active view", ex);
            }
            if (view == null) return null;
            return view.Properties.TryGetProperty(typeof(SqlCommandFilter), out SqlCommandFilter filter) ? filter : null;
        }

        /// <summary>profiles/&lt;active&gt;.json, created from the built-in profile when it does not exist yet.</summary>
        private static string EnsureActiveProfileFile()
        {
            var store = QuillHost.Store;
            var settings = store.LoadSettings();
            var name = settings.Formatting.ActiveProfile;
            if (string.IsNullOrWhiteSpace(name)) name = SettingsStore.BuiltInProfileName;
            var path = store.ProfilePath(name);
            if (!File.Exists(path))
            {
                store.SaveProfile(new FormatProfile { Name = name });
                Log.Write("Created profile " + path);
            }
            return path;
        }

        internal static void OpenDocument(string path)
        {
            var openDocument = QuillHost.Services?.Get<IVsUIShellOpenDocument>(typeof(SVsUIShellOpenDocument));
            if (openDocument != null)
            {
                var logicalView = Guids.LogicalViewTextView;
                int hr = openDocument.OpenDocumentViaProject(path, ref logicalView, out OleServiceProvider _, out IVsUIHierarchy _, out uint _, out IVsWindowFrame frame);
                if (hr >= 0 && frame != null)
                {
                    frame.Show();
                    return;
                }
                Log.Write($"OpenDocumentViaProject('{path}') returned 0x{hr:X8}; opening with the shell instead");
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }
}

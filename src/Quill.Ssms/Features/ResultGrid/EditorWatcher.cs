using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.ResultGrid
{
    /// <summary>
    /// Finds SSMS query windows as they are activated (IVsMonitorSelection, SEID_DocumentFrame: the frame's
    /// VSFPROPID_DocView is SSMS's SqlScriptEditorControl, a WinForms control, in SSMS 17 and 19), then watches
    /// each window's control tree with ControlAdded so every results grid is seen when SSMS creates it, during
    /// execution included. No polling; a window is walked once, later changes arrive as events.
    /// </summary>
    [ComVisible(true)]
    internal sealed class EditorWatcher : IVsSelectionEvents
    {
        private const uint SeidDocumentFrame = 2;    // VSConstants.VSSELELEMID.SEID_DocumentFrame
        private const int VsfPropIdDocView = -3001;  // __VSFPROPID.VSFPROPID_DocView
        private const string ScriptEditorTypeName = "Microsoft.SqlServer.Management.UI.VSIntegration.Editors.ScriptAndResultsEditorControl";

        private static readonly ConditionalWeakTable<Control, object> Watched = new ConditionalWeakTable<Control, object>();
        private static EditorWatcher _instance;
        private static IVsMonitorSelection _monitor;
        private readonly Action<Control> _onGrid;

        private EditorWatcher(Action<Control> onGrid)
        {
            _onGrid = onGrid;
        }

        /// <summary>The SSMS query window control that was active last (null before the first one).</summary>
        public static WeakReference<Control> LastEditor { get; private set; }

        /// <summary>Starts watching; <paramref name="onGrid"/> runs once per results grid, on the UI thread.</summary>
        public static bool Start(Action<Control> onGrid)
        {
            if (_instance != null) return true;
            _monitor = MonitorSelection();
            if (_monitor == null)
            {
                Log.Write("Results grid: IVsMonitorSelection not available, summary and copy as CSV are off");
                return false;
            }
            var watcher = new EditorWatcher(onGrid);
            int hr = _monitor.AdviseSelectionEvents(watcher, out uint _);
            if (hr < 0)
            {
                Log.Write($"Results grid: AdviseSelectionEvents returned 0x{hr:X8}");
                return false;
            }
            _instance = watcher;
            if (_monitor.GetCurrentElementValue(SeidDocumentFrame, out object frame) >= 0) watcher.OnFrame(frame);
            return true;
        }

        /// <summary>The active query window's editor control, asked from the shell now (null when none).</summary>
        public static Control ActiveEditor()
        {
            try
            {
                if (_monitor != null && _monitor.GetCurrentElementValue(SeidDocumentFrame, out object frame) >= 0)
                {
                    var editor = EditorOf(frame);
                    if (editor != null) return editor;
                }
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-active-editor", "Results grid: reading the active window failed: " + ex.Message);
            }
            return LastEditor != null && LastEditor.TryGetTarget(out var last) && !last.IsDisposed ? last : null;
        }

        public int OnElementValueChanged(uint elementid, object varValueOld, object varValueNew)
        {
            if (elementid == SeidDocumentFrame) OnFrame(varValueNew);
            return HResult.S_OK;
        }

        public int OnSelectionChanged(IVsHierarchy pHierOld, uint itemidOld, IVsMultiItemSelect pMISOld, ISelectionContainer pSCOld,
            IVsHierarchy pHierNew, uint itemidNew, IVsMultiItemSelect pMISNew, ISelectionContainer pSCNew) => HResult.S_OK;

        public int OnCmdUIContextChanged(uint dwCmdUICookie, int fActive) => HResult.S_OK;

        private void OnFrame(object frame)
        {
            try
            {
                var editor = EditorOf(frame);
                if (editor == null) return;
                LastEditor = new WeakReference<Control>(editor);
                Watch(editor);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-frame:" + ex.GetType().Name, "Results grid: watching a query window failed: " + ex);
            }
        }

        private static Control EditorOf(object frame)
        {
            if (!(frame is IVsWindowFrame f)) return null;
            if (f.GetProperty(VsfPropIdDocView, out object view) < 0) return null;
            return view is Control c && IsScriptEditor(c) ? c : null;
        }

        private static bool IsScriptEditor(Control c)
        {
            for (var t = c.GetType(); t != null; t = t.BaseType)
                if (t.FullName == ScriptEditorTypeName) return true;
            return false;
        }

        /// <summary>Reports the results grids under <paramref name="root"/> and every one added later.</summary>
        private void Watch(Control root)
        {
            if (root == null || root.IsDisposed || root is SummaryBar) return;
            if (GridAccess.IsResultsGrid(root))
            {
                if (Watched.TryGetValue(root, out _)) return;
                Watched.Add(root, null);
                _onGrid(root);
                return;
            }
            if (Watched.TryGetValue(root, out _)) return;
            Watched.Add(root, null);
            root.ControlAdded += OnControlAdded;
            foreach (Control child in root.Controls) Watch(child);
        }

        private void OnControlAdded(object sender, ControlEventArgs e)
        {
            try
            {
                Watch(e.Control);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-added:" + ex.GetType().Name, "Results grid: ControlAdded failed: " + ex);
            }
        }

        private static IVsMonitorSelection MonitorSelection()
        {
            var monitor = QuillHost.Services?.Get<IVsMonitorSelection>(typeof(SVsShellMonitorSelection));
            if (monitor != null) return monitor;
            try
            {
                // SSMS's own cache of the same service (SqlPackageBase ServiceCache.VSMonitorSelection, 17 and 19).
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name != "SqlPackageBase") continue;
                    var cache = asm.GetType("Microsoft.SqlServer.Management.UI.VSIntegration.ServiceCache");
                    var value = cache?.GetProperty("VSMonitorSelection", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                    return value as IVsMonitorSelection;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Results grid: ServiceCache.VSMonitorSelection failed: " + ex.Message);
            }
            return null;
        }
    }
}

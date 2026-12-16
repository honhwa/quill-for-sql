using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Quill.Core.Results;
using Quill.Core.Settings;
using Timer = System.Windows.Forms.Timer;

namespace Quill.Ssms.Features.ResultGrid
{
    /// <summary>
    /// Results grid summary (SQL Complete's aggregates bar) and the grid lookup Copy as CSV uses.
    ///
    /// Placement: a <see cref="SummaryBar"/> docked to the bottom of the results tab page, under the grids,
    /// where SQL Complete puts it. The SSMS status bar was the alternative, but SSMS owns it while a grid has
    /// focus (a one-second timer writes the grid's row/column there and clears the text when focus moves), so a
    /// summary there would flicker and vanish. The bar only adds a docked control to SSMS's tab page and never
    /// touches SSMS's own controls; if no tab page is found the status bar is used instead.
    ///
    /// Cost: selection changes are debounced (a mouse drag fires one per cell); up to
    /// <see cref="InlineCells"/> cells are aggregated on the UI thread, bigger selections on a background thread,
    /// and never more than ResultGrid.MaxSummaryCells cells.
    /// </summary>
    internal static class ResultGridFeature
    {
        private const int DebounceMs = 120;
        private const long InlineCells = 5000;

        private static readonly ConditionalWeakTable<Control, SummaryBar> BarOfGrid = new ConditionalWeakTable<Control, SummaryBar>();
        private static Timer _timer;
        private static WeakReference<Control> _pending;
        private static WeakReference<Control> _lastGrid;
        private static CancellationTokenSource _cts;
        private static int _generation;
        private static bool _started;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            if (EditorWatcher.Start(OnGrid)) Log.Write("Results grid: watching query windows for result grids");
        }

        /// <summary>
        /// The results grid a command should act on: the focused one, else the last one used in the active query
        /// window, else the first grid of that window. Null when there is none.
        /// </summary>
        public static Control ActiveGrid()
        {
            var focused = Control.FromChildHandle(GetFocus());
            for (var c = focused; c != null; c = c.Parent)
                if (GridAccess.IsResultsGrid(c)) return c;

            var editor = EditorWatcher.ActiveEditor();
            if (_lastGrid != null && _lastGrid.TryGetTarget(out var last) && !last.IsDisposed && last.Parent != null &&
                (editor == null || editor.Contains(last)))
                return last;
            return editor == null ? null : FirstGrid(editor);
        }

        private static Control FirstGrid(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (GridAccess.IsResultsGrid(child)) return child;
                var found = FirstGrid(child);
                if (found != null) return found;
            }
            return null;
        }

        private static void OnGrid(Control grid)
        {
            RowStripes.Attach(grid);
            HorizontalWheel.Attach(grid);
            if (!GridAccess.SubscribeSelectionChanged(grid, OnSelectionChanged)) return;
            grid.GotFocus += OnGridGotFocus;
            grid.ParentChanged += OnGridGone;
            grid.Disposed += OnGridGone;
        }

        private static void OnSelectionChanged(object sender, EventArgs e) => Schedule(sender as Control);

        private static void OnGridGotFocus(object sender, EventArgs e) => Schedule(sender as Control);

        /// <summary>A grid was removed or disposed (results cleared for a new execution): blank its summary.</summary>
        private static void OnGridGone(object sender, EventArgs e)
        {
            try
            {
                if (!(sender is Control grid) || (grid.Parent != null && !grid.IsDisposed)) return;
                if (!BarOfGrid.TryGetValue(grid, out var bar)) return;
                BarOfGrid.Remove(grid);
                Cancel();
                if (bar.IsDisposed || bar.Grid != grid) return;
                bar.Grid = null;
                bar.Clear();
                if (QuillHost.Engine.Settings.ResultGrid.SummaryPanel != SummaryPanelVisibility.Always) bar.Visible = false;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-gone", "Results grid: clearing the summary failed: " + ex);
            }
        }

        private static void Schedule(Control grid)
        {
            if (grid == null) return;
            try
            {
                _lastGrid = new WeakReference<Control>(grid);
                _pending = new WeakReference<Control>(grid);
                if (_timer == null)
                {
                    _timer = new Timer { Interval = DebounceMs };
                    _timer.Tick += OnTimer;
                }
                _timer.Stop();
                _timer.Start();
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-schedule", "Results grid: scheduling the summary failed: " + ex);
            }
        }

        private static void OnTimer(object sender, EventArgs e)
        {
            _timer.Stop();
            var pending = _pending;
            _pending = null;
            if (pending == null || !pending.TryGetTarget(out var grid)) return;
            try
            {
                Refresh(grid);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-refresh:" + ex.GetType().Name, "Results grid: summary failed: " + ex);
            }
        }

        private static void Refresh(Control grid)
        {
            if (grid.IsDisposed || grid.Parent == null) return;
            var settings = QuillHost.Engine.Settings.ResultGrid;
            var page = PageOf(grid);
            var bar = SummaryBar.Find(page);
            if (settings.SummaryPanel == SummaryPanelVisibility.Never)
            {
                if (bar != null) bar.Visible = false;
                return;
            }

            var snapshot = GridAccess.Snapshot(grid);
            if (snapshot == null) return;
            if (settings.SummaryPanel == SummaryPanelVisibility.WhenMultipleCellsSelected && snapshot.CellCount < 2)
            {
                if (bar != null) bar.Visible = false;
                return;
            }

            Cancel();
            int generation = ++_generation;
            long max = settings.MaxSummaryCells > 0 ? settings.MaxSummaryCells : long.MaxValue;
            int places = settings.DecimalPlaces;

            if (page == null)
            {
                // Unexpected layout: no tab page to dock into. Say it in the status bar instead.
                var result = Compute(snapshot, Math.Min(max, InlineCells), CancellationToken.None);
                if (result != null) QuillHost.SetStatus(SummaryFormatter.Format(result, places, CultureInfo.CurrentCulture));
                return;
            }

            bar = SummaryBar.Ensure(page);
            bar.Grid = grid;
            BarOfGrid.Remove(grid);
            BarOfGrid.Add(grid, bar);

            if (Math.Min(snapshot.CellCount, max) <= InlineCells)
            {
                Apply(bar, grid, Compute(snapshot, max, CancellationToken.None), places);
                return;
            }

            bar.SetSummary(null, "Calculating...");
            var cts = new CancellationTokenSource();
            _cts = cts;
            Task.Run(() => Compute(snapshot, max, cts.Token), cts.Token).ContinueWith(t =>
            {
                var result = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                QuillHost.OnUiThread(() =>
                {
                    if (generation != _generation || bar.IsDisposed) return;
                    Apply(bar, grid, result, places);
                });
            }, TaskScheduler.Default);
        }

        private static CellAggregates Compute(GridSnapshot snapshot, long maxCells, CancellationToken cancel)
        {
            try
            {
                return SelectionExport.Summarize(snapshot.Tables, snapshot.Reader, maxCells, nullTextIsNull: !snapshot.KnowsNulls,
                    culture: null, cancel: cancel);
            }
            catch (Exception ex)
            {
                // The storage goes away when results are cleared mid-calculation; nothing to show then.
                if (!cancel.IsCancellationRequested) QuillHost.LogOnce("grid-compute:" + ex.GetType().Name, "Results grid: reading cells failed: " + ex);
                return null;
            }
        }

        private static void Apply(SummaryBar bar, Control grid, CellAggregates result, int places)
        {
            if (bar.Grid != grid) return;
            if (result == null)
            {
                bar.Clear();
                return;
            }
            // Numbers in the grid's own culture (SSMS writes decimal and float values with ToString()).
            string note = result.Truncated ? "(first " + result.CellCount.ToString("N0", CultureInfo.CurrentCulture) + " cells)" : "";
            bar.SetSummary(SummaryFormatter.Parts(result, places, CultureInfo.CurrentCulture), note);
        }

        private static void Cancel()
        {
            var cts = _cts;
            _cts = null;
            if (cts == null) return;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>The results tab page that holds the grid (GridResultsTabPage), or null.</summary>
        private static TabPage PageOf(Control grid)
        {
            for (var c = grid.Parent; c != null; c = c.Parent)
                if (c is TabPage page) return page;
            return null;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();
    }
}

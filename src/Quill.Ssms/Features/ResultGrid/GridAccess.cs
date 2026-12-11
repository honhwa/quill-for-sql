using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Quill.Core.Results;

namespace Quill.Ssms.Features.ResultGrid
{
    /// <summary>
    /// Reflection adapter over SSMS's results grid (no reference to SSMS assemblies, whose versions differ per
    /// release). Same names in SSMS 17 (14.x) and SSMS 19 (16.200), checked by reflection over both:
    /// - Microsoft.SqlServer.Management.UI.Grid.GridControl (Microsoft.SqlServer.GridControl.dll):
    ///   SelectedCells (BlockOfCellsCollection of BlockOfCells: X, Y, Width, Height, in display columns for the
    ///   cell-block selection results grids use), event SelectionChanged, ColumnsNumber,
    ///   GetStorageColumnIndexByUIIndex(int), GetHeaderInfo(int storageColumn, out string, out Bitmap),
    ///   GridStorage (IGridStorage.GetCellDataAsString(long, int)).
    /// - Microsoft.SqlServer.Management.UI.VSIntegration.Editors.GridResultsGrid (SQLEditors.dll): the results
    ///   grid. Its storage is a QEResultSet: storage column 0 is the row number, data starts at 1, and
    ///   IsCellDataNull(long, int) tells NULL from the text 'NULL'.
    /// Anything missing makes the adapter report "not available" once; it never throws into SSMS.
    /// </summary>
    internal static class GridAccess
    {
        private const string GridControlTypeName = "Microsoft.SqlServer.Management.UI.Grid.GridControl";
        private const string ResultsGridTypeName = "Microsoft.SqlServer.Management.UI.VSIntegration.Editors.GridResultsGrid";
        private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private static Members _members;
        private static bool _failed;

        /// <summary>False once the grid's members could not be found (logged once).</summary>
        public static bool Available => !_failed;

        /// <summary>True for SSMS's query results grid (not the other grids SSMS draws, such as client statistics).</summary>
        public static bool IsResultsGrid(Control control)
        {
            if (control == null) return false;
            for (var t = control.GetType(); t != null; t = t.BaseType)
                if (t.FullName == ResultsGridTypeName) return true;
            return false;
        }

        /// <summary>Calls <paramref name="handler"/> whenever the grid's selection changes (mouse, keyboard or code).</summary>
        public static bool SubscribeSelectionChanged(Control grid, EventHandler handler)
        {
            var m = Resolve(grid);
            if (m == null) return false;
            try
            {
                // The event's delegate type (SelectionChangedEventHandler) is SSMS's; a (object, EventArgs) method
                // binds to it because SelectionChangedEventArgs derives from EventArgs.
                var type = m.SelectionChanged.EventHandlerType;
                var d = handler.Target == null ? Delegate.CreateDelegate(type, handler.Method) : Delegate.CreateDelegate(type, handler.Target, handler.Method);
                m.SelectionChanged.AddEventHandler(grid, d);
                return true;
            }
            catch (Exception ex)
            {
                Fail("SelectionChanged subscription", ex);
                return false;
            }
        }

        /// <summary>
        /// Reads the grid's current selection and binds a reader to its storage. UI thread only. Null when the
        /// grid cannot be read. The reader itself may be used from any thread (QEResultSet locks around reads).
        /// </summary>
        public static GridSnapshot Snapshot(Control grid)
        {
            var m = Resolve(grid);
            if (m == null || grid.IsDisposed) return null;
            try
            {
                int columns = (int)m.ColumnsNumber.GetValue(grid);
                var storageOf = new int[Math.Max(0, columns)];
                int rowNumberColumn = -1;
                for (int ui = 0; ui < columns; ui++)
                {
                    storageOf[ui] = (int)m.StorageIndex.Invoke(grid, new object[] { ui });
                    if (storageOf[ui] == 0) rowNumberColumn = ui;
                }

                var blocks = new List<CellBlock>();
                if (m.SelectedCells.GetValue(grid) is IEnumerable selected)
                {
                    foreach (object b in selected)
                    {
                        if (b == null) continue;
                        int x = (int)m.BlockX.GetValue(b);
                        long y = (long)m.BlockY.GetValue(b);
                        int width = (int)m.BlockWidth.GetValue(b);
                        long height = (long)m.BlockHeight.GetValue(b);
                        AddClipped(blocks, new CellBlock(y, x, height, width), rowNumberColumn, columns);
                    }
                }

                object storage = m.GridStorage.GetValue(grid);
                if (storage == null) return null;
                var text = BindText(storage);
                if (text == null) return null;
                var isNull = BindIsNull(storage);

                CellReader reader = (row, ui) =>
                {
                    int column = storageOf[ui];
                    string s = text(row, column);
                    // The grid shows NULL as "NULL": only then ask whether it is a real NULL (one lock, not two, per cell).
                    if (s == CellAggregator.NullText && isNull != null && isNull(row, column)) return null;
                    if (s == null) return null;
                    return s;
                };

                Func<int, string> header = ui => HeaderText(m, grid, storageOf[ui]);
                return new GridSnapshot(grid, SelectionLayout.Tables(blocks), reader, isNull != null, header);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-snapshot:" + ex.GetType().Name, "Results grid: reading the selection failed: " + ex);
                return null;
            }
        }

        /// <summary>Drops the row-number column from a block (it has no data), splitting the block if needed.</summary>
        private static void AddClipped(List<CellBlock> blocks, CellBlock b, int rowNumberColumn, int columns)
        {
            int start = Math.Max(0, b.Column);
            int end = Math.Min(columns, b.ColumnEnd);
            if (rowNumberColumn >= start && rowNumberColumn < end)
            {
                if (rowNumberColumn > start) blocks.Add(new CellBlock(b.Row, start, b.RowCount, rowNumberColumn - start));
                if (end > rowNumberColumn + 1) blocks.Add(new CellBlock(b.Row, rowNumberColumn + 1, b.RowCount, end - rowNumberColumn - 1));
            }
            else if (end > start)
            {
                blocks.Add(new CellBlock(b.Row, start, b.RowCount, end - start));
            }
        }

        private static string HeaderText(Members m, Control grid, int storageColumn)
        {
            try
            {
                var args = new object[] { storageColumn, null, null };
                m.HeaderInfo.Invoke(grid, args);
                return args[1] as string ?? "";
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("grid-header", "Results grid: reading a column header failed: " + ex.Message);
                return "";
            }
        }

        private static Func<long, int, string> BindText(object storage)
        {
            var method = FindStorageMethod(storage.GetType(), "GetCellDataAsString", typeof(string));
            if (method == null)
            {
                QuillHost.LogOnce("grid-storage", "Results grid: GetCellDataAsString not found on " + storage.GetType().FullName);
                return null;
            }
            return (Func<long, int, string>)Delegate.CreateDelegate(typeof(Func<long, int, string>), storage, method);
        }

        private static Func<long, int, bool> BindIsNull(object storage)
        {
            var method = FindStorageMethod(storage.GetType(), "IsCellDataNull", typeof(bool));
            return method == null ? null : (Func<long, int, bool>)Delegate.CreateDelegate(typeof(Func<long, int, bool>), storage, method, false);
        }

        /// <summary>A (long row, int column) method on the storage class, or on one of its interfaces.</summary>
        private static MethodInfo FindStorageMethod(Type type, string name, Type returnType)
        {
            var types = new[] { typeof(long), typeof(int) };
            var method = type.GetMethod(name, Instance, null, types, null);
            if (method == null)
            {
                foreach (var i in type.GetInterfaces())
                {
                    method = i.GetMethod(name, types);
                    if (method != null) break;
                }
            }
            return method != null && method.ReturnType == returnType ? method : null;
        }

        private static Members Resolve(Control grid)
        {
            if (_members != null) return _members;
            if (_failed || grid == null) return null;
            try
            {
                Type gridType = grid.GetType();
                while (gridType != null && gridType.FullName != GridControlTypeName) gridType = gridType.BaseType;
                if (gridType == null) return Fail("GridControl base type not found on " + grid.GetType().FullName);
                Type blockType = gridType.Assembly.GetType("Microsoft.SqlServer.Management.UI.Grid.BlockOfCells");
                var m = new Members
                {
                    SelectedCells = gridType.GetProperty("SelectedCells", Instance),
                    SelectionChanged = gridType.GetEvent("SelectionChanged", Instance),
                    ColumnsNumber = gridType.GetProperty("ColumnsNumber", Instance),
                    StorageIndex = gridType.GetMethod("GetStorageColumnIndexByUIIndex", Instance, null, new[] { typeof(int) }, null),
                    HeaderInfo = gridType.GetMethods(Instance).FirstOrDefault(IsBitmapHeaderInfo),
                    GridStorage = gridType.GetProperty("GridStorage", Instance),
                    BlockX = blockType?.GetProperty("X", Instance),
                    BlockY = blockType?.GetProperty("Y", Instance),
                    BlockWidth = blockType?.GetProperty("Width", Instance),
                    BlockHeight = blockType?.GetProperty("Height", Instance),
                };
                string missing = m.Missing();
                if (missing != null) return Fail("missing " + missing + " in " + gridType.Assembly.GetName());
                Log.Write("Results grid: adapter ready (" + gridType.Assembly.GetName() + ")");
                _members = m;
                return m;
            }
            catch (Exception ex)
            {
                return Fail("resolving members", ex);
            }
        }

        // GetHeaderInfo(int, out string, out Bitmap); the other overload ends with out GridCheckBoxState.
        private static bool IsBitmapHeaderInfo(MethodInfo method)
        {
            if (method.Name != "GetHeaderInfo") return false;
            var p = method.GetParameters();
            return p.Length == 3 && p[0].ParameterType == typeof(int) && p[1].ParameterType == typeof(string).MakeByRefType()
                && p[2].ParameterType.IsByRef && p[2].ParameterType.GetElementType()?.Name == "Bitmap";
        }

        private static Members Fail(string what, Exception ex = null)
        {
            _failed = true;
            Log.Write("Results grid features are off: " + what + (ex != null ? ": " + ex : ""));
            return null;
        }

        private sealed class Members
        {
            public PropertyInfo SelectedCells;
            public EventInfo SelectionChanged;
            public PropertyInfo ColumnsNumber;
            public MethodInfo StorageIndex;
            public MethodInfo HeaderInfo;
            public PropertyInfo GridStorage;
            public PropertyInfo BlockX;
            public PropertyInfo BlockY;
            public PropertyInfo BlockWidth;
            public PropertyInfo BlockHeight;

            public string Missing()
            {
                if (SelectedCells == null) return "GridControl.SelectedCells";
                if (SelectionChanged == null) return "GridControl.SelectionChanged";
                if (ColumnsNumber == null) return "GridControl.ColumnsNumber";
                if (StorageIndex == null) return "GridControl.GetStorageColumnIndexByUIIndex";
                if (HeaderInfo == null) return "GridControl.GetHeaderInfo";
                if (GridStorage == null) return "GridControl.GridStorage";
                if (BlockX == null || BlockY == null || BlockWidth == null || BlockHeight == null) return "BlockOfCells.X/Y/Width/Height";
                return null;
            }
        }
    }

    /// <summary>A grid's selection at one moment, plus a reader bound to its storage.</summary>
    internal sealed class GridSnapshot
    {
        private readonly Func<int, string> _header;

        public GridSnapshot(Control grid, IReadOnlyList<CellTable> tables, CellReader reader, bool knowsNulls, Func<int, string> header)
        {
            Grid = grid;
            Tables = tables;
            Reader = reader;
            KnowsNulls = knowsNulls;
            _header = header;
            foreach (var t in tables) CellCount += t.CellCount;
        }

        public Control Grid { get; }

        /// <summary>The selection without the row-number column, in display columns.</summary>
        public IReadOnlyList<CellTable> Tables { get; }

        /// <summary>(row, display column) to cell text, null for NULL. Any thread.</summary>
        public CellReader Reader { get; }

        /// <summary>True when NULL is known exactly (the reader returns null); otherwise "NULL" text means NULL.</summary>
        public bool KnowsNulls { get; }

        public long CellCount { get; }

        /// <summary>Column header text for a display column. UI thread only.</summary>
        public string Header(int displayColumn) => _header(displayColumn);
    }
}

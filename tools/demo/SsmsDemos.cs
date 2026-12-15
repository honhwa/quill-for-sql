using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Quill.Core.History;
using Quill.Core.Settings;
using Quill.Core.Tabs;
using Quill.Ssms;
using Quill.Ssms.Features.Execution;
using Quill.Ssms.Features.History;
using Quill.Ssms.Features.Tabs;

/// <summary>
/// Runs Quill for SSMS's own windows (compiled from src/Quill.Ssms) outside SSMS. A window is never shown: its
/// content is taken out, hosted in a Border with the window's look, laid out and rendered, and driven through its
/// own fields and methods.
/// </summary>
static class Ui
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static T New<T>(params object[] args) => (T)Activator.CreateInstance(typeof(T), Any, null, args, null);
    public static T Get<T>(object o, string field) => (T)o.GetType().GetField(field, Any).GetValue(o);
    public static object Call(object o, string method, params object[] args) => o.GetType().GetMethod(method, Any).Invoke(o, args);
    public static void Set(object o, string field, object value) => o.GetType().GetField(field, Any).SetValue(o, value);

    /// <summary>Runs the dispatcher for a while: timers, layout and continuations posted to it.</summary>
    public static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background, (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    public static Border Detach(Window w, Brush background = null)
    {
        var root = (UIElement)w.Content;
        w.Content = null;
        var host = new Border
        {
            Background = background ?? w.Background,
            BorderBrush = w.BorderBrush,
            BorderThickness = w.BorderThickness,
            Child = root,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };
        TextElement.SetFontFamily(host, w.FontFamily);
        TextElement.SetFontSize(host, w.FontSize);
        TextElement.SetForeground(host, w.Foreground);
        return host;
    }

    /// <summary>Lays the element out at this size (height NaN: as tall as it wants) and renders it at 2x.</summary>
    public static BitmapSource Render(FrameworkElement host, double width, double height = double.NaN)
    {
        double h = height;
        for (int pass = 0; pass < 2; pass++)
        {
            if (double.IsNaN(height))
            {
                host.Measure(new Size(width, double.PositiveInfinity));
                h = Math.Ceiling(host.DesiredSize.Height);
            }
            host.Measure(new Size(width, h));
            host.Arrange(new Rect(0, 0, width, h));
            host.UpdateLayout();
            Pump(15);
        }
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(width * 2), (int)Math.Ceiling(h * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(host);
        bmp.Freeze();
        return bmp;
    }

    public static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descendants(c)) yield return x;
        }
    }

    public static Point CenterIn(FrameworkElement e, Visual ancestor) =>
        e.TransformToAncestor(ancestor).Transform(new Point(e.ActualWidth / 2, e.ActualHeight / 2));
}

/// <summary>The tabs demo (tab names, the tab list, reopening, recovery) and the execution history demo.</summary>
static class SsmsDemos
{
    // The tab list and the history window over SSMS, in the frame's 960x540 units.
    static readonly Rect ListRect = new Rect(70, 48, 820, 432);
    // The history window is laid out at 1000x470 (its filters fit on one line from about 970) and drawn at 0.88.
    static readonly Size HistorySize = new Size(1000, 470);
    static readonly Rect HistoryRect = new Rect(40, 72, 880, 470 * 0.88);

    static void Setup(Recorder r)
    {
        // As in SSMS: the windows post their work back to the UI thread's dispatcher.
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var rules = r.E.Settings.EnvironmentRules;
        rules.Add(new EnvironmentRule { Server = "sql-prod-*", Environment = "Production" });
        rules.Add(new EnvironmentRule { Server = "sql-test-*", Environment = "Test" });
        rules.Add(new EnvironmentRule { Server = "localhost", Environment = "Development" });
        QuillHost.Engine = r.E;
    }

    static string DataFolder(string name)
    {
        var dir = Path.Combine(Renderer.RepoRoot(), "artifacts", "demo-data", name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string Format(Recorder r, string sql)
    {
        var f = r.E.FormatDocument(sql);
        if (!f.Success) throw new Exception("format failed: " + f.Message);
        return f.ApplyTo(sql);
    }

    static TabRecord Record(Recorder r, string ssmsName, string server, string sql, DateTime created)
    {
        var env = r.E.ResolveEnvironment(server, "Shop");
        return new TabRecord
        {
            SsmsName = ssmsName,
            Name = TabNamer.Suggest(sql) ?? ssmsName,
            Server = server,
            Database = "Shop",
            User = "SHOP\\analyst",
            Environment = env?.Name ?? "",
            CreatedUtc = created,
        };
    }

    static TabState State(Recorder r, string ssmsName, string server, string sql, DateTime created, DateTime? edited, DateTime? ran)
    {
        var rec = Record(r, ssmsName, server, sql, created);
        rec.LastEditUtc = edited;
        rec.LastExecUtc = ran;
        return new TabState { Record = rec, Sql = sql, AutoName = TabNamer.Suggest(sql) };
    }

    static DemoTab Tab(Recorder r, TabState s)
    {
        var env = string.IsNullOrEmpty(s.Record.Server) ? null : r.E.ResolveEnvironment(s.Record.Server, s.Record.Database);
        return new DemoTab
        {
            Name = s.DisplayName ?? s.Record.SsmsName,
            Server = s.Record.Server,
            Database = s.Record.Database,
            Environment = env?.Name ?? "",
            Color = env?.Color ?? "",
            Sql = s.Sql,
        };
    }

    /// <summary>Shows the strip with <paramref name="active"/> in front and its SQL in the editor.</summary>
    static void Strip(Recorder r, List<TabState> strip, TabState active)
    {
        r.Tabs = strip.Select(s => Tab(r, s)).ToList();
        r.ActiveTab = active == null ? -1 : strip.IndexOf(active);
        r.Text = active?.Sql ?? "";
        r.Caret = r.Text.Length;
    }

    static string Sql(string s) => s.Replace("\r\n", "\n");

    /// <summary>The pointer onto a row of the tab list: what the row's MouseEnter does (the hover color, and that window's SQL in the preview).</summary>
    static void Hover(Recorder r, TabListWindow list, Border host, int index, double seconds, double hold)
    {
        var hovered = Ui.Get<IList>(list, "_rows")[index];
        var element = (FrameworkElement)hovered.GetType().GetField("Element").GetValue(hovered);
        var at = element.TransformToAncestor(host).Transform(new Point(150, element.ActualHeight / 2));
        r.MoveTo(new Point(ListRect.X + at.X, ListRect.Y + at.Y), seconds);
        Ui.Set(list, "_hover", hovered);
        Ui.Call(list, "Paint");
        Ui.Call(list, "ShowPreview");
        r.Overlay = Ui.Render(host, ListRect.Width, ListRect.Height);
        r.Add(hold);
    }

    /// <summary>The pointer has left the rows (their panel's MouseLeave): the selected window shows again.</summary>
    static void Unhover(Recorder r, TabListWindow list, Border host)
    {
        Ui.Set(list, "_hover", null);
        Ui.Call(list, "Paint");
        Ui.Call(list, "ShowPreview");
        r.Overlay = Ui.Render(host, ListRect.Width, ListRect.Height);
    }

    // ------------------------------------------------------------------ tabs

    public static List<Frame> Tabs()
    {
        var r = new Recorder();
        Setup(r);
        var store = TabsFeature.Store = new TabStore(DataFolder("tabs"));
        var now = DateTime.UtcNow;

        var top = State(r, "SQLQuery1.sql", "sql-prod-01", Format(r,
            "select c.Name, c.City, count(o.OrderId) as Orders, sum(o.Total) as Spent from Sales.Customers c join Sales.Orders o on o.CustomerId = c.CustomerId " +
            "where o.OrderDate >= '2026-11-01' group by c.Name, c.City order by Spent desc"),
            now.AddHours(-5), now.AddMinutes(-9), now.AddMinutes(-8));
        var fix = State(r, "SQLQuery2.sql", "sql-test-01", Format(r,
            "update Sales.Orders set Status = 3, ShippedAt = sysdatetime() where OrderId in (10452, 10453)"),
            now.AddHours(-4), now.AddMinutes(-40), now.AddMinutes(-38));
        var proc = State(r, "SQLQuery3.sql", "localhost", Sql(Schema.ProcDefinition.Replace("CREATE PROCEDURE", "ALTER PROCEDURE")),
            now.AddHours(-3), now.AddMinutes(-25), null);

        // Closed windows Quill kept
        void Closed(string name, string server, string sql, double hoursAgo)
        {
            var rec = Record(r, name, server, sql, now.AddHours(-hoursAgo - 1));
            rec.LastEditUtc = now.AddHours(-hoursAgo - 0.5);
            rec.LastExecUtc = now.AddHours(-hoursAgo - 0.4);
            rec.ClosedUtc = now.AddHours(-hoursAgo);
            store.Save(rec, sql);
        }
        Closed("SQLQuery4.sql", "sql-prod-01", Format(r,
            "-- late shipments\nselect o.OrderId, o.OrderDate, c.Name, c.Email from Sales.Orders o join Sales.Customers c on c.CustomerId = o.CustomerId " +
            "where o.ShippedAt is null and o.OrderDate < dateadd(day, -3, getdate()) order by o.OrderDate"), 2);
        Closed("SQLQuery2.sql", "sql-test-01", "EXEC Sales.GetOrderLines @OrderId = 10452;", 26);
        Closed("SQLQuery6.sql", "localhost", Format(r,
            "select top (10) p.Name, sum(ol.Quantity) as Sold from Sales.OrderLines ol join Sales.Products p on p.ProductId = ol.ProductId " +
            "group by p.Name order by Sold desc"), 50);
        Closed("SQLQuery1.sql", "sql-prod-01", Format(r,
            "-- month-end totals\nselect year(o.OrderDate) as Year, month(o.OrderDate) as Month, sum(o.Total) as Total from Sales.Orders o " +
            "group by year(o.OrderDate), month(o.OrderDate) order by Year, Month"), 75);
        Closed("SQLQuery3.sql", "sql-prod-01", Format(r,
            "select o.OrderId, o.ShippedAt, datediff(day, o.OrderDate, o.ShippedAt) as Days from Sales.Orders o where o.ShippedAt >= '2026-12-01' order by Days desc"), 120);

        var strip = new List<TabState> { top, fix, proc };

        // 1. Names from the SQL
        r.Scene = 1; r.Caption = "Query windows are named after their SQL";
        Strip(r, strip, top);
        r.Add(1.0);
        var products = State(r, "SQLQuery5.sql", "localhost", "", now, null, null);
        products.AutoName = null;
        strip.Add(products);
        Strip(r, strip, products);
        r.Add(0.35, key: "Ctrl+N");
        r.Type("select * from Sales.Products where Discontinued = 1", showList: false, perChar: 0.03);
        products.Sql = r.Text;
        products.Record.LastEditUtc = DateTime.UtcNow;
        r.Add(0.3);
        products.AutoName = TabNamer.Suggest(products.Sql);
        Strip(r, strip, products);
        r.Add(1.2);

        // 2. The tab list
        r.Scene = 2; r.Caption = "Ctrl+K, Ctrl+T: every query window, open or closed, with its SQL";
        TabsFeature.Open.Clear();
        TabsFeature.Open.AddRange(strip);
        TabsFeature.Active = products;
        r.Add(0.3, key: "Ctrl+K, Ctrl+T");
        var list = Ui.New<TabListWindow>(false);
        var host = Ui.Detach(list);
        Ui.Pump(250); // the closed windows' SQL loads on a worker thread
        r.Overlay = Ui.Render(host, ListRect.Width, ListRect.Height);
        r.OverlayRect = ListRect;
        r.Pointer = new Point(700, 330);
        r.Add(1.4);

        r.Caption = "Point at a window to see its SQL";
        Hover(r, list, host, 2, 0.6, 1.0);
        Hover(r, list, host, 3, 0.3, 1.0);
        Hover(r, list, host, 4, 0.35, 1.1);
        Hover(r, list, host, 5, 0.3, 1.0);

        // Up to the search box: leaving the rows shows the selected window again
        r.Caption = "Type to search tab names, servers and the SQL inside";
        var filter = Ui.Get<TextBox>(list, "_filter");
        var box = Ui.CenterIn(filter, host);
        r.MoveTo(new Point(ListRect.X + box.X + 160, ListRect.Y + box.Y + 2), 0.6);
        Unhover(r, list, host);
        r.Add(0.3);
        foreach (char c in "shipped")
        {
            filter.Text += c;
            Ui.Pump(150);
            r.Overlay = Ui.Render(host, ListRect.Width, ListRect.Height);
            r.Add(0.09);
        }
        r.Add(0.9);
        Ui.Call(list, "Move", 1);
        r.Overlay = Ui.Render(host, ListRect.Width, ListRect.Height);
        r.Add(0.25, key: "Down");
        r.Add(1.2);

        // Enter: what the list's Choose does (TabsFeature.Reopen), shown here without closing the list's own way
        var rows = Ui.Get<IList>(list, "_rows");
        var row = rows[Ui.Get<int>(list, "_selected")];
        var chosen = (TabRecord)row.GetType().GetField("Closed").GetValue(row) ?? throw new Exception("the selected row is not a closed window");
        r.Add(0.2, key: "Enter");
        r.Overlay = null;
        r.Pointer = null;
        var reopened = new TabState { Record = chosen.Clone(), Sql = store.ReadText(chosen.Id) };
        reopened.Record.ClosedUtc = null;
        reopened.AutoName = TabNamer.Suggest(reopened.Sql);
        strip.Add(reopened);
        Strip(r, strip, reopened);
        r.Caption = "Enter switches to it, or reopens a closed one";
        r.Add(0.2, key: "Enter");
        r.Add(1.2);

        // 3. Ctrl+Shift+T: a window closed by mistake (its × clicked), then brought back
        r.Scene = 3; r.Caption = "Closed a window by mistake?";
        r.Pointer = new Point(560, 260);
        r.Add(0.8);
        r.MoveTo(Renderer.CloseButton(r.Tabs, r.ActiveTab), 0.8);
        r.Add(0.4);
        r.Click(() =>
        {
            strip.Remove(reopened);
            Strip(r, strip, products);
        });
        r.Add(1.2);
        r.MoveTo(new Point(620, 300), 0.6);
        r.Caption = "Ctrl+Shift+T brings it back, SQL and all";
        r.Add(0.9);
        r.Add(0.35, key: "Ctrl+Shift+T");
        strip.Add(reopened);
        Strip(r, strip, reopened);
        r.Add(0.65, key: "Ctrl+Shift+T");
        r.Add(1.8);
        r.Pointer = null;

        // 4. SSMS ends with the windows open
        r.Scene = 4; r.Caption = "SSMS ended with query windows open?";
        r.Ended = true;
        r.Tabs = new List<DemoTab>();
        r.Add(2.0);
        var ended = DateTime.UtcNow.AddMinutes(-1);
        var recovered = new List<TabRecord>();
        foreach (var s in strip)
        {
            var rec = s.Record.Clone();
            rec.Name = s.DisplayName ?? rec.SsmsName;
            rec.ClosedUtc = ended;
            rec.Ended = true;
            store.Save(rec, s.Sql);
            recovered.Add(rec);
        }
        TabsFeature.Recovered = recovered;
        TabsFeature.Open.Clear();
        TabsFeature.Active = null;
        r.Ended = false;
        Strip(r, new List<TabState>(), null);
        r.Caption = "At the next start, Quill offers them back";
        r.Add(0.9);

        // The notification, as TabsFeature.OfferRecovered words it
        var content = new ToastContent
        {
            Title = recovered.Count + " query windows from last time",
            Accent = Color.FromRgb(0xE2, 0xB9, 0x3B),
            DurationSeconds = 0,
        };
        content.Lines.Add("SSMS ended with them still open. Quill kept the SQL.");
        content.Lines.Add("Click to see them in Quill's tab list.");
        var toast = Ui.New<NotificationToast>(content, (Action)null, IntPtr.Zero);
        var toastHost = Ui.Detach(toast);
        var toastImage = Ui.Render(toastHost, toast.Width);
        double th = toastImage.PixelHeight / 2.0;
        r.Toast = toastImage;
        r.ToastRect = new Rect(960 - toast.Width - 14, 490 - th - 14, toast.Width, th);
        r.MoveTo(new Point(430, 250));
        r.Add(2.2);
        r.MoveTo(new Point(r.ToastRect.X + 150, r.ToastRect.Y + th / 2 + 6), 0.9);
        r.Add(0.4);

        var list2 = Ui.New<TabListWindow>(true);
        var host2 = Ui.Detach(list2);
        Ui.Pump(250);
        var listImage = Ui.Render(host2, ListRect.Width, ListRect.Height);
        r.Click(() =>
        {
            r.Toast = null;
            r.Overlay = listImage;
        });
        r.Caption = "Their SQL is all there, marked \"SSMS ended\"";
        r.Add(1.2);
        Hover(r, list2, host2, 1, 0.7, 1.3);
        Hover(r, list2, host2, 2, 0.35, 1.3);
        r.Caption = "Reopen them in one go";
        var reopen = Ui.Descendants(host2).OfType<Button>().First(b => Ui.Descendants(b).OfType<TextBlock>().Any(t => t.Text.StartsWith("Reopen all", StringComparison.Ordinal)));
        var at = Ui.CenterIn(reopen, host2);
        r.MoveTo(new Point(ListRect.X + at.X, ListRect.Y + at.Y + 3), 0.9);
        Unhover(r, list2, host2);
        r.Add(0.6);
        r.Click(() =>
        {
            r.Overlay = null;
            Strip(r, strip, reopened);
            r.Caption = "Every window back, as it was";
        });
        r.Add(2.8);
        return r.Frames;
    }

    // ------------------------------------------------------------------ history

    public static List<Frame> History()
    {
        var r = new Recorder();
        Setup(r);
        var store = HistoryFeature.Store = new HistoryStore(DataFolder("history"));
        var now = DateTime.UtcNow;
        string Env(string server) => r.E.ResolveEnvironment(server, "Shop")?.Name ?? "";
        void Ran(double hoursAgo, string server, string doc, string sql, double seconds, string error = null)
        {
            store.Append(new HistoryEntry
            {
                TimestampUtc = now.AddHours(-hoursAgo),
                Server = server,
                Database = "Shop",
                User = "SHOP\\analyst",
                Document = doc,
                Environment = Env(server),
                Duration = TimeSpan.FromSeconds(seconds),
                Outcome = error == null ? HistoryOutcome.Succeeded : HistoryOutcome.Failed,
                Error = error,
                Text = sql,
            });
        }

        string spend = Format(r, "select c.Name, c.City, count(o.OrderId) as Orders, sum(o.Total) as Spent from Sales.Customers c join Sales.Orders o on o.CustomerId = c.CustomerId " +
            "where o.OrderDate >= '2026-11-01' group by c.Name, c.City order by Spent desc");
        Ran(0.15, "sql-prod-01", "Customers, Orders", "select c.Name, c.City, count(o.OrderId) as Orders, sum(o.Total) as Spent from Sales.Customers c join Sales.Orders o on o.CustomerId = c.CustomerId " +
            "where o.OrderDate >= '2026-11-01' group by c.Name, c.City order by Spent desc", 1.8);
        Ran(0.6, "sql-test-01", "UPDATE Orders", "update Sales.Orders set Status = 3, ShippedAt = sysdatetime() where OrderId in (10452, 10453)", 0.04);
        Ran(1.2, "sql-test-01", "UPDATE Orders", "select o.OrderId, o.Status, o.ShippedAt from Sales.Orders o where o.OrderId in (10452, 10453)", 0.02);
        Ran(2.5, "localhost", "PROC GetCustomerOrders", Sql(Schema.ProcDefinition.Replace("CREATE PROCEDURE", "ALTER PROCEDURE")), 0.09);
        Ran(3.1, "localhost", "PROC GetCustomerOrders", "EXEC Sales.GetCustomerOrders @CustomerId = 1042, @Since = '2026-06-01';", 0.3);
        Ran(5.0, "sql-prod-01", "late shipments", Format(r,
            "-- late shipments\nselect o.OrderId, o.OrderDate, c.Name, c.Email from Sales.Orders o join Sales.Customers c on c.CustomerId = o.CustomerId " +
            "where o.ShippedAt is null and o.OrderDate < dateadd(day, -3, getdate()) order by o.OrderDate"), 2.4);
        Ran(5.2, "sql-prod-01", "late shipments", "select o.OrderId, o.ShipDate from Sales.Orders o where o.ShipDate is null", 0.01, "Invalid column name 'ShipDate'.");
        Ran(26, "sql-test-01", "EXEC GetOrderLines", "EXEC Sales.GetOrderLines @OrderId = 10452;", 0.12);
        Ran(30, "localhost", "OrderLines, Products",
            "select top (10) p.Name, sum(ol.Quantity) as Sold from Sales.OrderLines ol join Sales.Products p on p.ProductId = ol.ProductId group by p.Name order by Sold desc", 0.7);
        Ran(49, "sql-prod-01", "Customers", "select count(*) as Active from Sales.Customers c where c.IsActive = 1", 0.2);
        Ran(52, "sql-prod-01", "Customers",
            "select c.City, count(*) as Customers from Sales.Customers c where c.IsActive = 1 group by c.City order by Customers desc", 0.6);
        Ran(74, "sql-prod-01", "month-end totals", Format(r,
            "-- month-end totals\nselect year(o.OrderDate) as Year, month(o.OrderDate) as Month, sum(o.Total) as Total from Sales.Orders o " +
            "group by year(o.OrderDate), month(o.OrderDate) order by Year, Month"), 6.5);
        Ran(98, "sql-test-01", "Products", "update Sales.Products set Discontinued = 1 where Category = 'Seasonal'", 0.05);
        Ran(121, "localhost", "Customers", "select c.CustomerId, c.Name, c.Email from Sales.Customers c where c.Email is null or c.Email not like '%@%'", 0.15);

        var top = State(r, "SQLQuery1.sql", "sql-prod-01", spend, now.AddHours(-5), now.AddMinutes(-9), now.AddMinutes(-8));
        var fix = State(r, "SQLQuery2.sql", "sql-test-01", Format(r,
            "update Sales.Orders set Status = 3, ShippedAt = sysdatetime() where OrderId in (10452, 10453)"), now.AddHours(-4), null, null);
        var proc = State(r, "SQLQuery3.sql", "localhost", Sql(Schema.ProcDefinition.Replace("CREATE PROCEDURE", "ALTER PROCEDURE")), now.AddHours(-3), null, null);
        var strip = new List<TabState> { top, fix, proc };

        r.Scene = 1; r.Caption = "Tools > Quill > Execution History: every query you ran";
        Strip(r, strip, top);
        r.Pointer = new Point(700, 330);
        r.Add(1.0);
        var w = Ui.New<HistoryWindow>();
        Ui.Get<Button>(w, "_import").Visibility = Visibility.Collapsed;
        var host = Ui.Detach(w, SystemColors.ControlBrush);
        Ui.Call(w, "Requery");
        Ui.Pump(300);
        var listView = Ui.Get<ListView>(w, "_list");
        // In SSMS the window has the focus, so its selection shows in the active color.
        var active = (DependencyPropertyKey)typeof(Selector).GetField("IsSelectionActivePropertyKey", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        listView.SetValue(active, true);
        r.Overlay = Ui.Render(host, HistorySize.Width, HistorySize.Height);
        r.OverlayRect = HistoryRect;
        r.OverlayTitle = w.Title;
        r.Add(1.6);

        r.Caption = "Search the SQL of everything you ran";
        var search = Ui.Get<TextBox>(w, "_search");
        r.MoveTo(InHistory(Ui.CenterIn(search, host), dx: 70), 0.7);
        r.Click();
        r.Add(0.2);
        foreach (char c in "Customers")
        {
            search.Text += c;
            Ui.Pump(20);
            r.Overlay = Ui.Render(host, HistorySize.Width, HistorySize.Height);
            r.Add(0.08);
        }
        Ui.Pump(450); // the search waits for a pause in typing, then queries on a worker thread
        r.Overlay = Ui.Render(host, HistorySize.Width, HistorySize.Height);
        r.Add(1.3);

        r.Scene = 2; r.Caption = "Click one to see its SQL";
        void Pick(int index, double seconds)
        {
            var row = (FrameworkElement)listView.ItemContainerGenerator.ContainerFromIndex(index);
            r.MoveTo(InHistory(row.TransformToAncestor(host).Transform(new Point(300, row.ActualHeight / 2))), seconds);
            r.Add(0.15);
            listView.SelectedIndex = index;
            Ui.Pump(30);
            var image = Ui.Render(host, HistorySize.Width, HistorySize.Height);
            r.Click(() => r.Overlay = image);
        }
        Pick(0, 0.6);
        r.Add(1.1);
        Pick(1, 0.35);
        r.Add(1.6);

        r.Scene = 3; r.Caption = "Open in New Query: back in a window, on the same server and database";
        r.MoveTo(InHistory(Ui.CenterIn(Ui.Get<Button>(w, "_open"), host)), 0.8);
        r.Add(0.15);
        Ui.Call(w, "OpenSelected");
        var entry = (HistoryEntry)listView.SelectedItem.GetType().GetProperty("Entry").GetValue(listView.SelectedItem);
        var opened = State(r, "SQLQuery4.sql", entry.Server, QueryWindowOpener.Opened, DateTime.UtcNow, null, null);
        strip.Add(opened);
        var openedImage = Ui.Render(host, HistorySize.Width, HistorySize.Height);
        r.Click(() =>
        {
            Strip(r, strip, opened);
            r.Overlay = openedImage;
        });
        r.Add(1.3);
        // The close button Renderer.DrawWindow draws on the title bar above the window
        r.MoveTo(new Point(HistoryRect.Right - 22, HistoryRect.Y - 15), 0.7);
        r.Add(0.15);
        r.Click(() =>
        {
            r.Overlay = null;
            r.OverlayTitle = null;
        });
        r.MoveTo(new Point(HistoryRect.Right - 60, 300), 0.6);
        r.Add(2.0);
        return r.Frames;
    }

    /// <summary>A point in the history window's own layout, where it is drawn in the frame (scaled into HistoryRect).</summary>
    static Point InHistory(Point p, double dx = 0)
    {
        double scale = HistoryRect.Width / HistorySize.Width;
        return new Point(HistoryRect.X + (p.X + dx) * scale, HistoryRect.Y + p.Y * scale);
    }
}

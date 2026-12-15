using System.Collections.Generic;

// The alias rename demo: a query with three joins, then type over an alias where it is declared and press Tab,
// as in SSMS. The hint, the highlights and every rename come from Quill.Core.
static class RenameDemo
{
    const string Query =
"select c.Name, c.Email, c.City, o.OrderId, o.OrderDate, o.Total, ol.Quantity, ol.UnitPrice, p.Name as Product, p.Category\n" +
"from Sales.Customers c join Sales.Orders o on o.CustomerId = c.CustomerId\n" +
"join Sales.OrderLines ol on ol.OrderId = o.OrderId join Sales.Products p on p.ProductId = ol.ProductId\n" +
"where c.IsActive = 1 and o.OrderDate >= '2026-01-01' and p.Discontinued = 0\n" +
"order by c.Name, o.OrderDate desc";

    public static List<Frame> Build()
    {
        var r = new Recorder();
        r.Text = Query;
        r.Format();

        // 1. c to cust
        r.Scene = 1; r.Caption = "Rename an alias: type over it where it's declared";
        r.Caret = 0;
        r.Add(0.8);
        r.Caret = AfterDeclaration(r.Text, "Sales.Customers", "c");
        r.Add(0.25);
        r.Add(0.9).Highlights = r.Highlights();
        Rename(r, back: 0, type: "ust", "Tab renames every reference to it");

        // 2. ol to line
        r.Scene = 2; r.Caption = "Any alias, anywhere in the query";
        r.Caret = AfterDeclaration(r.Text, "Sales.OrderLines", "ol");
        r.Add(0.25);
        r.Add(0.8).Highlights = r.Highlights();
        Rename(r, back: 2, type: "line", "Tab renames every reference to it");

        // 3. p to o is refused, p to prod is not
        r.Scene = 3; r.Caption = "A name that's already taken is refused";
        r.Caret = AfterDeclaration(r.Text, "Sales.Products", "p");
        r.Add(0.25);
        r.Add(0.7).Highlights = r.Highlights();
        r.StartRename();
        r.Backspace();
        r.Type("o", showList: false, perChar: 0.12);
        r.Add(0.3);
        r.Add(1.5).Rename = r.RenameHint();
        r.Backspace();
        r.Caption = "Any other name is fine";
        r.Type("prod", showList: false, perChar: 0.11);
        r.Add(0.3);
        var hint = r.RenameHint();
        r.Add(1.0).Rename = hint;
        r.Add(0.2, key: "Tab").Rename = hint;
        r.ApplyRename();
        r.Caption = "Every reference renamed, in one undo";
        r.Add(0.2, key: "Tab");
        r.Add(2.2).Highlights = r.Highlights();
        return r.Frames;
    }

    /// <summary>Types over the alias the caret is after (Backspace <paramref name="back"/> times, then the new
    /// letters), waits for the hint, presses Tab and holds on the result.</summary>
    static void Rename(Recorder r, int back, string type, string after)
    {
        r.StartRename();
        for (int i = 0; i < back; i++) r.Backspace();
        r.Type(type, showList: false, perChar: 0.11);
        r.Add(0.3);
        var hint = r.RenameHint();
        r.Add(1.2).Rename = hint;
        r.Add(0.2, key: "Tab").Rename = hint;
        r.ApplyRename();
        r.Caption = after;
        r.Add(0.2, key: "Tab");
        r.Add(1.3).Highlights = r.Highlights();
    }

    /// <summary>The offset right after the alias declared for <paramref name="table"/> ("Sales.Customers AS c|").</summary>
    static int AfterDeclaration(string text, string table, string alias)
    {
        int t = text.IndexOf(table + " ", System.StringComparison.Ordinal);
        if (t < 0) throw new System.Exception(table + " not found");
        int a = text.IndexOf(" " + alias, t + table.Length, System.StringComparison.Ordinal);
        return a + 1 + alias.Length;
    }
}

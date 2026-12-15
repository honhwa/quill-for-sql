using System;
using System.Collections.Generic;
using System.Linq;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Settings;

// The demo as a list of frames. Every text change comes from Quill.Core, the way a host calls it: completion
// lists (filtered like the SSMS list), snippet expansion, keyword case while typing, Tab expansions and Format
// Document, all with the built-in settings and profile.

sealed class Popup
{
    public List<CompletionItem> Items;
    public int Selected;
    public int Anchor;
}

sealed class Frame
{
    public string Text;
    public int Caret;
    public Popup Popup;
    /// <summary>What the "Press Tab" hint offers, None for no hint.</summary>
    public ExpansionKind Hint;
    public string Caption;
    public string Key;
    public double Seconds;
    public int Scene;
    /// <summary>Highlighted occurrences (the identifier at the caret), or null.</summary>
    public IReadOnlyList<TextSpan> Highlights;
    /// <summary>The alias rename hint beside the declaration, or null.</summary>
    public RenameHint Rename;

    // The SSMS demos (SsmsDemos.cs)
    /// <summary>The query tabs, or null for the single "Query 1" tab.</summary>
    public List<DemoTab> Tabs;
    public int ActiveTab;
    /// <summary>One of Quill's windows over SSMS, rendered from its real code (2x), and where it goes.</summary>
    public System.Windows.Media.Imaging.BitmapSource Overlay;
    public System.Windows.Rect OverlayRect;
    /// <summary>A title bar drawn above the overlay (for a window with normal chrome), or null.</summary>
    public string OverlayTitle;
    public System.Windows.Media.Imaging.BitmapSource Toast;
    public System.Windows.Rect ToastRect;
    /// <summary>SSMS is not running: the desktop instead of its window.</summary>
    public bool Ended;
    public System.Windows.Point? Pointer;
    /// <summary>A click spreading from the pointer's tip, 0 to 1; below 0 for none.</summary>
    public double Ring = -1;
}

/// <summary>A query tab in the strip: its name and the environment its connection belongs to.</summary>
sealed class DemoTab
{
    public string Name;
    public string Server, Database, Environment;
    public string Color;
    public string Sql = "";
}

sealed class RenameHint
{
    public int Start, End;
    public string Old, New, Error;
    public int Count;
}

sealed class Recorder
{
    public readonly QuillEngine E = new QuillEngine(new QuillSettings(), new FormatProfile());
    public readonly StaticMetadata M = Schema.Build();
    public readonly List<Frame> Frames = new List<Frame>();
    public string Text = "";
    public int Caret;
    public string Caption = "";
    public int Scene;

    // What the SSMS demos show around the editor; copied into every frame.
    public List<DemoTab> Tabs;
    public int ActiveTab;
    public System.Windows.Media.Imaging.BitmapSource Overlay;
    public System.Windows.Rect OverlayRect;
    public string OverlayTitle;
    public System.Windows.Media.Imaging.BitmapSource Toast;
    public System.Windows.Rect ToastRect;
    public bool Ended;
    public System.Windows.Point? Pointer;

    public Frame Add(double seconds, Popup popup = null, string key = null, ExpansionKind hint = ExpansionKind.None)
    {
        var f = new Frame { Text = Text, Caret = Caret, Popup = popup, Hint = hint, Caption = Caption, Key = key, Seconds = seconds, Scene = Scene,
            Tabs = Tabs?.ToList(), ActiveTab = ActiveTab, Overlay = Overlay, OverlayRect = OverlayRect, OverlayTitle = OverlayTitle,
            Toast = Toast, ToastRect = ToastRect, Ended = Ended, Pointer = Pointer };
        Frames.Add(f);
        return f;
    }

    /// <summary>
    /// Glides the pointer to <paramref name="to"/>, easing in and out on a slight curve as a hand moves it, at 30
    /// frames a second. With no pointer yet it just appears there.
    /// </summary>
    public void MoveTo(System.Windows.Point to, double seconds = 0.6)
    {
        if (Pointer == null)
        {
            Pointer = to;
            return;
        }
        var from = Pointer.Value;
        double dx = to.X - from.X, dy = to.Y - from.Y, len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1) return;
        int n = Math.Max(2, (int)Math.Round(seconds * 30));
        for (int i = 1; i <= n; i++)
        {
            double t = (double)i / n;
            double e = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            double bow = Math.Sin(Math.PI * e) * len * 0.06;
            Pointer = new System.Windows.Point(from.X + dx * e - dy / len * bow, from.Y + dy * e + dx / len * bow);
            Add(seconds / n);
        }
    }

    /// <summary>
    /// Clicks where the pointer is: a ring spreads from its tip and "Click" shows on a key chip. What the click does
    /// (<paramref name="does"/>, which changes what the frames show) appears a moment after the press.
    /// </summary>
    public void Click(Action does = null)
    {
        const int n = 9;
        for (int i = 0; i < n; i++)
        {
            if (i == 2) does?.Invoke();
            Add(1.0 / 30, key: "Click").Ring = (double)i / (n - 1);
        }
    }

    Popup ListAt(Func<CompletionItem, bool> pick = null)
    {
        var list = E.Complete(Text, Caret, M);
        if (list.IsEmpty) return null;
        var sorted = CompletionMatcher.FilterAndSort(list.Items, list.Prefix, E.Settings.Completion);
        if (sorted.Count == 0) return null;
        var items = sorted.Take(8).ToList();
        var best = CompletionMatcher.Best(sorted, list.Prefix, E.Settings.Completion);
        int sel = pick == null ? Math.Max(0, items.IndexOf(best)) : Math.Max(0, items.FindIndex(i => pick(i)));
        return new Popup { Items = items, Selected = sel, Anchor = list.ReplaceStart };
    }

    public void Type(string chars, bool showList = true, double perChar = 0.085)
    {
        foreach (char c in chars)
        {
            Text = Text.Insert(Caret, c.ToString());
            Caret++;
            if (QuillEngine.IsWordDelimiter(c))
            {
                var edit = E.CaseWordBeforeCaret(Text, Caret);
                if (edit.HasValue) Text = edit.Value.ApplyTo(Text);
            }
            Popup p = null;
            if (showList && (char.IsLetterOrDigit(c) || c == '_')) p = ListAt();
            Add(perChar, p);
        }
    }

    /// <summary>A still frame, with SSMS's "Press Tab" hint when Tab would expand something at the caret.</summary>
    public void Hold(double seconds) => Add(seconds, hint: E.ExpansionAt(Text, Caret, M));

    /// <summary>Shows the list with the item picked, then commits it with the key.</summary>
    public CompletionItem Commit(Func<CompletionItem, bool> pick, string key, double showFor = 0.45)
    {
        var list = E.Complete(Text, Caret, M);
        var item = CompletionMatcher.FilterAndSort(list.Items, list.Prefix, E.Settings.Completion).FirstOrDefault(pick) ?? throw new Exception("item not in list at " + Caret + ": " + string.Join(", ", list.Items.Take(10)));
        var popup = ListAt(pick);
        Add(showFor, popup);
        Add(0.18, popup, key);
        if (item.Kind == CompletionKind.Snippet && item.Snippet != null)
        {
            var x = E.ExpandSnippet(Text, list.ReplaceStart, list.ReplaceLength, item.Snippet);
            Text = x.ApplyTo(Text);
            Caret = x.Caret;
        }
        else
        {
            Text = Text.Remove(list.ReplaceStart, list.ReplaceLength).Insert(list.ReplaceStart, item.InsertText);
            Caret = list.ReplaceStart + (item.CaretOffset ?? item.InsertText.Length);
        }
        return item;
    }

    public void Expand(string key = "Tab")
    {
        var x = E.ExpandAtCaret(Text, Caret, M) ?? throw new Exception("nothing to expand at " + Caret);
        Text = Text.Remove(x.Start, x.Length).Insert(x.Start, x.NewText);
        Caret = x.Caret;
    }

    /// <summary>The occurrences SSMS highlights at the caret once it rests.</summary>
    public IReadOnlyList<TextSpan> Highlights() => E.OccurrencesAt(Text, Caret, M);

    public void Backspace(double seconds = 0.14)
    {
        Text = Text.Remove(Caret - 1, 1);
        Caret--;
        Add(seconds, key: "Backspace");
    }

    // An alias rename session, as SSMS runs it: the text from before the declaration was first changed, and the
    // alias found there.
    AliasRename _alias;
    string _base;

    public void StartRename()
    {
        _alias = E.AliasDeclarationAt(Text, Caret) ?? throw new Exception("no alias declared at " + Caret);
        _base = Text;
    }

    (string name, int start) CurrentName()
    {
        int start = _alias.Declaration.Start, suffix = _base.Length - _alias.Declaration.End;
        return (Text.Substring(start, Text.Length - start - suffix), start);
    }

    /// <summary>What the hint shows for the name as typed so far, null when it shows nothing.</summary>
    public RenameHint RenameHint()
    {
        var (name, start) = CurrentName();
        if (name.Length == 0 || name == _base.Substring(_alias.Declaration.Start, _alias.Declaration.Length)) return null;
        var plan = _alias.RenameTo(name);
        if (!plan.Success && !plan.Taken) return null;
        return new RenameHint { Start = start, End = start + name.Length, Old = _alias.OldName, New = plan.NewName, Count = plan.ReferenceEdits.Count, Error = plan.Success ? null : plan.Error };
    }

    /// <summary>Tab: renames the references (edits in the old text's offsets, moved past the changed declaration).</summary>
    public int ApplyRename()
    {
        var (name, _) = CurrentName();
        var plan = _alias.RenameTo(name);
        if (!plan.Success) throw new Exception("rename refused: " + plan.Error);
        int delta = Text.Length - _base.Length, declEnd = _alias.Declaration.End;
        foreach (var e in plan.ReferenceEdits.OrderByDescending(e => e.Start))
        {
            int at = e.Start >= declEnd ? e.Start + delta : e.Start;
            Text = Text.Remove(at, e.Length).Insert(at, e.NewText);
            if (at < Caret) Caret += e.NewText.Length - e.Length;
        }
        _alias = null;
        return plan.ReferenceEdits.Count;
    }

    public void Format()
    {
        var r = E.FormatDocument(Text);
        if (!r.Success) throw new Exception("format failed: " + r.Message);
        Caret = r.MapOffset(Caret);
        Text = r.ApplyTo(Text);
    }
}

static class Script
{
    public const string Messy =
"select c.Name, count(*) as Orders,sum(o.Total) as Spent\n" +
"from Sales.Customers c join Sales.Orders o on o.CustomerId=c.CustomerId\n" +
"  where o.OrderDate >= '2026-01-01' and c.IsActive = 1 group by c.Name order by Spent desc";

    public static List<Frame> Build(string demo)
    {
        switch (demo)
        {
            case "rename": return RenameDemo.Build();
            case "tabs": return SsmsDemos.Tabs();
            case "history": return SsmsDemos.History();
            default: return Readme();
        }
    }

    static List<Frame> Readme()
    {
        var r = new Recorder();

        // 1. Snippets, then a table with its alias
        r.Scene = 1; r.Caption = "Snippets: type a shortcut, press Tab";
        r.Add(0.6);
        r.Type("ssf");
        r.Commit(i => i.Kind == CompletionKind.Snippet && i.Label.Equals("ssf", StringComparison.OrdinalIgnoreCase), "Tab");
        r.Add(0.7, key: "Tab");
        r.Caption = "Tables and columns, with an alias picked for you";
        r.Type("Ord");
        r.Commit(i => i.Label.EndsWith("Orders"), "Tab");
        r.Add(0.8, key: "Tab");

        // 2. * to the column list
        r.Scene = 2; r.Caption = "Tab on * lists the columns";
        r.Caret = r.Text.IndexOf('*') + 1;
        r.Hold(1.0);
        r.Add(0.15, key: "Tab", hint: ExpansionKind.Columns);
        r.Expand();
        r.Add(1.6, key: "Tab");

        // 3. ALTER PROCEDURE name to the definition
        r.Scene = 3; r.Caption = "Tab after ALTER PROCEDURE brings in its definition";
        r.Text = ""; r.Caret = 0;
        r.Add(0.35);
        r.Type("alter procedure ", showList: false, perChar: 0.055);
        r.Type("GetC");
        r.Commit(i => i.Label.EndsWith("GetCustomerOrders"), "Tab");
        r.Hold(0.9);
        r.Add(0.15, key: "Tab", hint: ExpansionKind.Definition);
        r.Expand();
        r.Add(2.0, key: "Tab");

        // 4. Format Document
        r.Scene = 4; r.Caption = "Ctrl+K, Ctrl+D formats the document";
        r.Text = Messy; r.Caret = Messy.Length;
        r.Add(1.5);
        r.Add(0.25, key: "Ctrl+K, Ctrl+D");
        r.Format();
        r.Add(2.6, key: "Ctrl+K, Ctrl+D");
        return r.Frames;
    }
}

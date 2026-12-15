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

    public Frame Add(double seconds, Popup popup = null, string key = null, ExpansionKind hint = ExpansionKind.None)
    {
        var f = new Frame { Text = Text, Caret = Caret, Popup = popup, Hint = hint, Caption = Caption, Key = key, Seconds = seconds, Scene = Scene };
        Frames.Add(f);
        return f;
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

    public static List<Frame> Build()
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

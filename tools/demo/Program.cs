using System;
using System.Linq;

/// <summary>
/// QuillDemo [demo] probe       prints every state of the demo (text, caret, completion list)
/// QuillDemo [demo] &lt;folder&gt;   renders the frames and frames.txt (an ffmpeg concat list) into the folder
///
/// demo: main (the default: snippets, completion, Tab expansions, formatting), rename (alias rename), tabs (the
/// tab list, reopening and recovery) or history (execution history).
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string demo = args.Length == 2 ? args[0] : "main";
        if (args.Length < 1 || args.Length > 2 || Array.IndexOf(new[] { "main", "rename", "tabs", "history" }, demo) < 0)
        {
            Console.Error.WriteLine("usage: QuillDemo [main|rename|tabs|history] probe | QuillDemo [main|rename|tabs|history] <frames folder>");
            return 2;
        }
        var frames = Script.Build(demo);
        string target = args[args.Length - 1];
        if (target != "probe") return Renderer.Run(frames, target);

        string last = null;
        foreach (var f in frames)
        {
            string state = f.Text.Insert(f.Caret, "|");
            if (state != last) Console.WriteLine("---- scene " + f.Scene + "\n" + state);
            last = state;
            Console.WriteLine("   " + f.Seconds + "s" + (f.Key != null ? " key " + f.Key : "") + (f.Hint != Quill.Core.Completion.ExpansionKind.None ? " hint " + f.Hint : ""));
            if (f.Highlights != null && f.Highlights.Count > 0)
                Console.WriteLine("   highlights: " + string.Join(", ", f.Highlights.Select(h => f.Text.Substring(h.Start, h.Length) + "@" + h.Start)));
            if (f.Rename != null)
                Console.WriteLine("   rename hint: " + (f.Rename.Error ?? $"Tab: rename {f.Rename.Old} to {f.Rename.New} ({f.Rename.Count} references)"));
            if (f.Tabs != null)
                Console.WriteLine("   tabs: " + string.Join(" | ", f.Tabs.Select((t, n) => (n == f.ActiveTab ? "*" : "") + t.Name + " (" + t.Environment + ")")));
            if (f.Overlay != null) Console.WriteLine("   overlay " + (f.OverlayTitle ?? "") + " " + f.OverlayRect);
            if (f.Toast != null) Console.WriteLine("   toast " + f.ToastRect);
            if (f.Ended) Console.WriteLine("   (SSMS not running)");
            if (f.Pointer != null) Console.WriteLine("   pointer " + f.Pointer + (f.Ring >= 0 ? " click " + f.Ring.ToString("0.00") : ""));
            if (f.Popup != null)
                Console.WriteLine("   list: " + string.Join(" | ", f.Popup.Items.Select((i, n) => (n == f.Popup.Selected ? "> " : "") + i.Kind + " " + i.Label)));
        }
        Console.WriteLine("total " + frames.Sum(f => f.Seconds) + "s, " + frames.Count + " frames");
        return 0;
    }
}

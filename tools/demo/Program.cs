using System;
using System.Linq;

/// <summary>
/// QuillDemo [rename] probe       prints every state of the demo (text, caret, completion list)
/// QuillDemo [rename] &lt;folder&gt;   renders the frames and frames.txt (an ffmpeg concat list) into the folder
///
/// Without "rename": the README demo (snippets, completion, Tab expansions, formatting). With it: alias rename.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string demo = args.Length == 2 ? args[0] : "main";
        if (args.Length < 1 || args.Length > 2 || (demo != "main" && demo != "rename"))
        {
            Console.Error.WriteLine("usage: QuillDemo [rename] probe | QuillDemo [rename] <frames folder>");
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
            if (f.Popup != null)
                Console.WriteLine("   list: " + string.Join(" | ", f.Popup.Items.Select((i, n) => (n == f.Popup.Selected ? "> " : "") + i.Kind + " " + i.Label)));
        }
        Console.WriteLine("total " + frames.Sum(f => f.Seconds) + "s, " + frames.Count + " frames");
        return 0;
    }
}

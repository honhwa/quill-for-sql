using System;
using System.Linq;

/// <summary>
/// QuillDemo probe           prints every state of the demo (text, caret, completion list)
/// QuillDemo &lt;folder&gt;       renders the frames and frames.txt (an ffmpeg concat list) into the folder
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("usage: QuillDemo probe | QuillDemo <frames folder>");
            return 2;
        }
        var frames = Script.Build();
        if (args[0] != "probe") return Renderer.Run(frames, args[0]);

        string last = null;
        foreach (var f in frames)
        {
            string state = f.Text.Insert(f.Caret, "|");
            if (state != last) Console.WriteLine("---- scene " + f.Scene + "\n" + state);
            last = state;
            Console.WriteLine("   " + f.Seconds + "s" + (f.Key != null ? " key " + f.Key : "") + (f.Hint != Quill.Core.Completion.ExpansionKind.None ? " hint " + f.Hint : ""));
            if (f.Popup != null)
                Console.WriteLine("   list: " + string.Join(" | ", f.Popup.Items.Select((i, n) => (n == f.Popup.Selected ? "> " : "") + i.Kind + " " + i.Label)));
        }
        Console.WriteLine("total " + frames.Sum(f => f.Seconds) + "s, " + frames.Count + " frames");
        return 0;
    }
}

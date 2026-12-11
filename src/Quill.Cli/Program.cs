using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Quill.Core;
using Quill.Core.Json;
using Quill.Core.Settings;

namespace Quill.Cli
{
    internal static class Program
    {
        private const string Usage = @"quill - SQL formatter and tools

Usage:
  quill format [files...] [options]     Format files (or stdin) and print the result
      --write                           Rewrite the files in place
      --check                           Exit 1 if any file would change
      --at <offset>                     Format only the statement at a character offset
      --range <start>:<end>             Format only the statements in a character range
  quill check <file> [--server s] [--database d]
                                        List destructive statements (execution warnings)
  quill import-devart <profile.xml> [--name <name>] [--out <file.json>]
                                        Convert a dbForge SQL Complete profile to a Quill profile
  quill profile                         Print the active profile as JSON
  quill settings-dir                    Print the settings directory

Common options:
  --profile <name|file.json>            Use this profile instead of the active one
  --settings-dir <dir>                  Settings directory (default: %APPDATA%\Quill or $QUILL_HOME)
  --defaults                            Ignore settings files and use built-in defaults";

        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = new UTF8Encoding(false);
            if (args.Length == 0 || args[0] == "-h" || args[0] == "--help")
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }
            try
            {
                var cmd = args[0];
                var opts = Options.Parse(args.Skip(1).ToArray());
                switch (cmd)
                {
                    case "format": return Format(opts);
                    case "check": return Check(opts);
                    case "import-devart": return ImportDevart(opts);
                    case "profile":
                        Console.WriteLine(JsonBinder.Write(LoadEngine(opts).Profile));
                        return 0;
                    case "settings-dir":
                        Console.WriteLine(Store(opts).Directory);
                        return 0;
                    default:
                        Console.Error.WriteLine("Unknown command: " + cmd);
                        Console.Error.WriteLine(Usage);
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("quill: " + ex.Message);
                return 3;
            }
        }

        private static SettingsStore Store(Options o) => new SettingsStore(o.Get("settings-dir"));

        private static QuillEngine LoadEngine(Options o)
        {
            QuillSettings settings;
            FormatProfile profile;
            if (o.Has("defaults"))
            {
                settings = new QuillSettings();
                profile = new FormatProfile();
            }
            else
            {
                var store = Store(o);
                settings = store.LoadSettings();
                profile = store.LoadActiveProfile(settings);
            }
            var p = o.Get("profile");
            if (!string.IsNullOrEmpty(p))
            {
                if (File.Exists(p)) profile = JsonBinder.Read<FormatProfile>(File.ReadAllText(p));
                else profile = Store(o).LoadProfile(p);
            }
            return new QuillEngine(settings, profile);
        }

        private static int Format(Options o)
        {
            var engine = LoadEngine(o);
            var files = o.Positional.Count == 0 ? new List<string> { "-" } : o.Positional;
            bool write = o.Has("write"), check = o.Has("check");
            int changed = 0, failed = 0;
            foreach (var file in files)
            {
                var text = file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file);
                FormatResult r;
                if (o.Has("at")) r = engine.FormatStatementAt(text, int.Parse(o.Get("at")));
                else if (o.Has("range"))
                {
                    var parts = o.Get("range").Split(':');
                    int s = int.Parse(parts[0]), e = int.Parse(parts[1]);
                    r = engine.FormatRange(text, s, e - s);
                }
                else r = engine.FormatDocument(text);

                if (!r.Success) failed++;
                if (r.Message != null) Console.Error.WriteLine((file == "-" ? "" : file + ": ") + r.Message);
                foreach (var d in r.Diagnostics) Console.Error.WriteLine("  " + d);
                if (r.Changed) changed++;
                if (check) continue;
                var result = r.ApplyTo(text);
                if (write && file != "-")
                {
                    if (r.Changed) File.WriteAllText(file, result, new UTF8Encoding(HasBom(file)));
                }
                else Console.Out.Write(result);
            }
            if (check) return changed > 0 ? 1 : 0;
            return failed > 0 ? 1 : 0;
        }

        private static bool HasBom(string file)
        {
            var b = new byte[3];
            using (var f = File.OpenRead(file))
                return f.Read(b, 0, 3) == 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        }

        private static int Check(Options o)
        {
            var engine = LoadEngine(o);
            if (o.Positional.Count == 0) throw new ArgumentException("check needs a file");
            var text = o.Positional[0] == "-" ? Console.In.ReadToEnd() : File.ReadAllText(o.Positional[0]);
            var warnings = o.Has("server") || o.Has("database")
                ? engine.CheckExecution(text, o.Get("server") ?? "", o.Get("database") ?? "")
                : engine.FindDestructiveStatements(text);
            if (o.Has("server") || o.Has("database"))
                Console.WriteLine("Environment: " + engine.ResolveEnvironment(o.Get("server") ?? "", o.Get("database") ?? "").Name);
            foreach (var w in warnings) Console.WriteLine($"line {w.Line}: {w.Kind} {w.Target} - {w.Description}");
            return warnings.Count > 0 ? 1 : 0;
        }

        private static int ImportDevart(Options o)
        {
            if (o.Positional.Count == 0) throw new ArgumentException("import-devart needs a profile .xml");
            var path = o.Positional[0];
            var name = o.Get("name") ?? Path.GetFileNameWithoutExtension(path);
            var result = DevartProfileImporter.Import(File.ReadAllText(path), name);
            foreach (var n in result.Notes) Console.Error.WriteLine("note: " + n);
            var json = JsonBinder.Write(result.Profile);
            var output = o.Get("out");
            if (output == null)
            {
                Console.WriteLine(json);
                return 0;
            }
            if (output == "store")
            {
                var store = Store(o);
                store.SaveProfile(result.Profile);
                Console.Error.WriteLine("Saved " + store.ProfilePath(result.Profile.Name));
                return 0;
            }
            File.WriteAllText(output, json + Environment.NewLine);
            Console.Error.WriteLine("Wrote " + output);
            return 0;
        }

        private sealed class Options
        {
            private readonly Dictionary<string, string> _named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<string> Positional { get; } = new List<string>();

            private static readonly HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "write", "check", "defaults" };

            public static Options Parse(string[] args)
            {
                var o = new Options();
                for (int i = 0; i < args.Length; i++)
                {
                    var a = args[i];
                    if (a.StartsWith("--"))
                    {
                        var key = a.Substring(2);
                        if (Flags.Contains(key)) o._named[key] = "true";
                        else if (i + 1 < args.Length) o._named[key] = args[++i];
                        else throw new ArgumentException("Missing value for " + a);
                    }
                    else o.Positional.Add(a);
                }
                return o;
            }

            public bool Has(string key) => _named.ContainsKey(key);
            public string Get(string key) => _named.TryGetValue(key, out var v) ? v : null;
        }
    }
}

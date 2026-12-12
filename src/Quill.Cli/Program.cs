using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.SqlClient;
using Quill.Core;
using Quill.Core.Completion;
using Quill.Core.Crud;
using Quill.Core.History;
using Quill.Import;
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
  quill import-snippets <file.snippet|folder>... [--write]
                                        Convert SQL Complete .snippet files (your own are in
                                        %ProgramData%\Devart\dbForge SQL Complete\Snippets\My Snippets) and
                                        print them; --write adds them to snippets.json (same shortcut: replaced)
  quill complete [file] --server <s> --database <d> [--at <offset>] [--top <n>]
                                        Print the completion list at the caret ('|' in the text marks it,
                                        or --at), then the Tab expansion there, using live metadata
      --user <login> --password <pw>    SQL login (default: Windows authentication)
  quill crud <schema.table> --server <s> --database <d>
                                        Print the CRUD procedures for a table (settings.crud), formatted
      --user <login> --password <pw>    SQL login (default: Windows authentication)
  quill crud --templates                Print the built-in CRUD templates (a starting point for crud.*.template)
  quill import-history [ExecutedQueries.db] [--history-folder <dir>]
                                        Import dbForge SQL Complete's execution history (default:
                                        %APPDATA%\Devart\dbForge SQL Complete\ExecutedQueries\ExecutedQueries.db)
                                        into Quill's history folder; entries already there are skipped
  quill signature [file] [--server <s> --database <d>] [--at <offset>]
                                        Print the parameter info at the caret ('|' or --at)
  quill occurrences [file] [--server <s> --database <d>] [--at <offset>]
                                        Print the references highlighted for the identifier at the caret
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
                    case "import-snippets": return ImportSnippets(opts);
                    case "complete": return Complete(opts);
                    case "crud": return Crud(opts);
                    case "import-history": return ImportHistory(opts);
                    case "signature": return Signature(opts);
                    case "occurrences": return OccurrencesCommand(opts);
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
            List<Snippet> snippets = null;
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
                snippets = store.LoadSnippets();
            }
            var p = o.Get("profile");
            if (!string.IsNullOrEmpty(p))
            {
                if (File.Exists(p)) profile = JsonBinder.Read<FormatProfile>(File.ReadAllText(p));
                else profile = Store(o).LoadProfile(p);
            }
            return new QuillEngine(settings, profile, snippets);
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

        private static int Complete(Options o)
        {
            var engine = LoadEngine(o);
            string file = o.Positional.Count > 0 ? o.Positional[0] : "-";
            string text = file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file);
            int caret;
            if (o.Has("at")) caret = int.Parse(o.Get("at"));
            else
            {
                caret = text.IndexOf('|');
                if (caret < 0) caret = text.Length;
                else text = text.Remove(caret, 1);
            }

            ICompletionMetadata md = null;
            if (o.Has("server"))
            {
                var live = new LiveMetadata(o.Get("server"), o.Get("database") ?? "master", o.Get("user"), o.Get("password"));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var model = live.Current;
                Console.WriteLine($"-- metadata: {model.Name}, {model.Objects.Count} objects, {model.Objects.Sum(x => x.Columns.Count)} columns, {model.ForeignKeys.Count} foreign keys, loaded in {sw.ElapsedMilliseconds} ms");
                md = live;
            }

            var sw2 = System.Diagnostics.Stopwatch.StartNew();
            var list = engine.Complete(text, caret, md);
            long ms = sw2.ElapsedMilliseconds;
            int top = o.Has("top") ? int.Parse(o.Get("top")) : 40;
            var sorted = CompletionMatcher.FilterAndSort(list.Items, list.Prefix.TrimStart('['), engine.Settings.Completion);
            Console.WriteLine($"-- context: {list.Context}; prefix '{list.Prefix}'; replace [{list.ReplaceStart}+{list.ReplaceLength}]; {list.Items.Count} items ({sorted.Count} matching) in {ms} ms");
            foreach (var i in sorted.Take(top))
                Console.WriteLine($"{i.Kind,-15} {i.Label,-40} => {i.InsertText.Replace("\n", "\\n")}{(i.CaretOffset != null ? "  (caret " + i.CaretOffset + ")" : "")}");
            var edit = engine.ExpandAtCaret(text, caret, md);
            if (edit != null)
            {
                Console.WriteLine($"-- Tab expands [{edit.Start}+{edit.Length}] to:");
                Console.WriteLine(edit.NewText);
            }
            var snippet = engine.ExpandSnippetAtCaret(text, caret);
            if (snippet != null)
            {
                string fields = string.Join(", ", snippet.Fields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase));
                Console.WriteLine($"-- snippet at the caret{(engine.Settings.Completion.CommitSnippetsImmediately ? " (Tab expands it)" : "")}: [{snippet.Start}+{snippet.Length}], caret {snippet.Caret}{(snippet.SelectionLength > 0 ? " selecting " + snippet.SelectionLength : "")}{(fields.Length > 0 ? ", fields: " + fields : "")}");
                Console.WriteLine(snippet.NewText);
            }
            return 0;
        }

        private static int Crud(Options o)
        {
            if (o.Has("templates"))
            {
                foreach (var op in new[] { CrudOperation.Select, CrudOperation.Insert, CrudOperation.Update, CrudOperation.Delete })
                    Console.WriteLine($"-- crud.{op.ToString().ToLowerInvariant()}.template\n{CrudTemplates.For(op, null)}");
                return 0;
            }
            if (o.Positional.Count == 0) throw new ArgumentException("crud needs a table name (schema.table)");
            if (!o.Has("server")) throw new ArgumentException("crud needs --server (and --database)");
            var engine = LoadEngine(o);
            var name = CrudTarget.Parse(o.Positional[0]) ?? throw new ArgumentException("not a table name: " + o.Positional[0]);
            var database = o.Get("database") ?? "master";
            var md = new LiveMetadata(o.Get("server"), database, o.Get("user"), o.Get("password"));
            var table = CrudTarget.Resolve(md, name, out string error, out _);
            if (table == null)
            {
                Console.Error.WriteLine("quill: " + error);
                return 1;
            }
            var result = engine.GenerateCrud(table, string.IsNullOrEmpty(name.Database) ? database : name.Database);
            Console.Error.WriteLine("-- " + result.Message);
            foreach (var d in result.Diagnostics) Console.Error.WriteLine("  " + d);
            if (!result.Success) return 1;
            Console.Out.Write(result.Script);
            return result.Diagnostics.Count > 0 ? 1 : 0;
        }

        /// <summary>The input text (file or stdin) and the caret: --at, or a '|' marker that is removed.</summary>
        private static string ReadWithCaret(Options o, out int caret)
        {
            string file = o.Positional.Count > 0 ? o.Positional[0] : "-";
            string text = file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file);
            if (o.Has("at")) caret = int.Parse(o.Get("at"));
            else
            {
                caret = text.IndexOf('|');
                if (caret < 0) caret = text.Length;
                else text = text.Remove(caret, 1);
            }
            return text;
        }

        private static ICompletionMetadata LiveOrNone(Options o) =>
            o.Has("server") ? new LiveMetadata(o.Get("server"), o.Get("database") ?? "master", o.Get("user"), o.Get("password")) : null;

        private static int Signature(Options o)
        {
            var engine = LoadEngine(o);
            string text = ReadWithCaret(o, out int caret);
            var md = LiveOrNone(o);
            if (md != null) _ = md.Current;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = engine.SignatureAt(text, caret, md);
            long ms = sw.ElapsedMilliseconds;
            if (r == null)
            {
                Console.WriteLine($"-- no parameter info here ({ms} ms)");
                return 1;
            }
            Console.WriteLine($"-- {r.Signature.Kind}; argument {r.ArgumentIndex}{(r.NamedArgument != null ? " (" + r.NamedArgument + ")" : "")}; call [{r.ApplicableStart}+{r.ApplicableLength}]; {ms} ms");
            Console.WriteLine(r.Signature.Label);
            var active = r.Active;
            if (active != null) Console.WriteLine(new string(' ', active.LabelStart) + new string('^', Math.Max(1, active.Label.Length)));
            if (!string.IsNullOrEmpty(r.Signature.Documentation)) Console.WriteLine(r.Signature.Documentation);
            if (active != null && !string.IsNullOrEmpty(active.Documentation)) Console.WriteLine(active.Name + ": " + active.Documentation);
            return 0;
        }

        private static int OccurrencesCommand(Options o)
        {
            var engine = LoadEngine(o);
            string text = ReadWithCaret(o, out int caret);
            var md = LiveOrNone(o);
            if (md != null) _ = md.Current;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var spans = engine.OccurrencesAt(text, caret, md);
            Console.WriteLine($"-- {spans.Count} occurrence(s) in {sw.ElapsedMilliseconds} ms");
            foreach (var s in spans)
            {
                int line = 1 + text.Take(s.Start).Count(c => c == '\n');
                int col = s.Start - (text.LastIndexOf('\n', Math.Max(0, s.Start - 1)) + 1) + 1;
                Console.WriteLine($"{line}:{col} [{s.Start}+{s.Length}] {text.Substring(s.Start, s.Length)}");
            }
            return spans.Count > 0 ? 0 : 1;
        }

        /// <summary>Completion metadata read straight from a server (the CLI's stand-in for the SSMS cache).</summary>
        private sealed class LiveMetadata : ICompletionMetadata
        {
            private readonly string _server, _database, _user, _password;
            private readonly Dictionary<string, DatabaseModel> _models = new Dictionary<string, DatabaseModel>(StringComparer.OrdinalIgnoreCase);
            private List<string> _names;

            public LiveMetadata(string server, string database, string user, string password)
            {
                _server = server;
                _database = database;
                _user = user;
                _password = password;
            }

            private SqlConnection Open(string database)
            {
                var b = new SqlConnectionStringBuilder { DataSource = _server, InitialCatalog = database, TrustServerCertificate = true, ApplicationName = "Quill CLI" };
                if (string.IsNullOrEmpty(_user)) b.IntegratedSecurity = true;
                else
                {
                    b.UserID = _user;
                    b.Password = _password ?? "";
                }
                var c = new SqlConnection(b.ConnectionString);
                c.Open();
                return c;
            }

            public DatabaseModel Current => GetDatabase(_database);

            public DatabaseModel GetDatabase(string name)
            {
                if (_models.TryGetValue(name, out var m)) return m;
                using (var c = Open(name)) m = MetadataLoader.Load(c, name);
                return _models[name] = m;
            }

            public IReadOnlyList<string> DatabaseNames
            {
                get
                {
                    if (_names == null)
                        using (var c = Open("master")) _names = MetadataLoader.LoadDatabaseNames(c);
                    return _names;
                }
            }

            public string GetDefinition(string database, string schema, string name)
            {
                using (var c = Open(database ?? _database)) return MetadataLoader.LoadDefinition(c, schema, name);
            }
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

        private static int ImportSnippets(Options o)
        {
            if (o.Positional.Count == 0) throw new ArgumentException("import-snippets needs .snippet files or a folder");
            var imported = new List<Snippet>();
            foreach (var p in o.Positional)
            {
                var files = Directory.Exists(p) ? Directory.GetFiles(p, "*.snippet", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray() : new[] { p };
                foreach (var f in files)
                {
                    try
                    {
                        var list = SnippetImporter.Import(File.ReadAllText(f));
                        if (list.Count == 0) Console.Error.WriteLine("note: no snippet in " + f);
                        imported.AddRange(list);
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"skipped {f}: {ex.Message}");
                    }
                }
            }
            if (!o.Has("write"))
            {
                Console.Write(SnippetFile.Write(imported));
                return 0;
            }
            var store = Store(o);
            var all = store.LoadSnippets();
            // Never overwrite a snippets.json that does not parse: it would lose the user's snippets.
            if (store.LastError != null) throw new InvalidOperationException(store.LastError);
            int replaced = SnippetImporter.Merge(all, imported);
            store.SaveSnippets(all);
            Console.Error.WriteLine($"Imported {imported.Count} snippets into {store.SnippetsPath} ({replaced} replaced, {all.Count} in total)");
            return 0;
        }

        private static int ImportHistory(Options o)
        {
            var settings = o.Has("defaults") ? new QuillSettings() : Store(o).LoadSettings();
            var source = o.Positional.Count > 0 ? o.Positional[0] : SqlCompleteHistory.DefaultPath;
            var engine = new QuillEngine(settings, new FormatProfile());
            var store = HistoryStore.FromSettings(settings.History, Store(o).Directory);
            if (o.Has("history-folder")) store = new HistoryStore(o.Get("history-folder")) { MaxScriptSizeKb = settings.History.MaxScriptSizeKb };

            // Counts only: the history holds the user's queries, which are never printed.
            var entries = SqlCompleteHistory.Read(source, (server, database) =>
            {
                var name = engine.ResolveEnvironment(server, database).Name;
                return name == EnvironmentDefinition.NotSpecified ? "" : name;
            }, out var stats);
            Console.Error.WriteLine($"Read {stats.Queries} executed queries from {source}" +
                (stats.PreviewOnly > 0 ? $" ({stats.PreviewOnly} have only SQL Complete's 200-character preview)" : "") +
                (stats.Unreadable > 0 ? $", skipped {stats.Unreadable} without a date or text" : ""));
            int added = store.Import(entries, out int duplicates);
            Console.Error.WriteLine($"Imported {added} entries into {store.Folder}" + (duplicates > 0 ? $" ({duplicates} were already there)" : ""));
            return 0;
        }

        private sealed class Options
        {
            private readonly Dictionary<string, string> _named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public List<string> Positional { get; } = new List<string>();

            private static readonly HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "write", "check", "defaults", "templates" };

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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Quill.Core.Compare
{
    /// <summary>One step of an update script, as DacFx announces it (PRINT N'Dropping Procedure [dbo].[X]...').</summary>
    public sealed class SchemaOperation
    {
        /// <summary>Create, Alter, Drop, Rebuild, Refresh or Rename.</summary>
        public string Verb { get; set; } = "";

        /// <summary>What it is, in lower case: procedure, user-defined table type, default constraint on...</summary>
        public string What { get; set; } = "";

        /// <summary>[schema].[name]</summary>
        public string Name { get; set; } = "";

        /// <summary>The table its statement changes (ALTER TABLE [x] ADD CONSTRAINT...), or null.</summary>
        public string Table { get; set; }

        /// <summary>One of the differences picked (or part of one), not something DacFx added because of them.</summary>
        public bool Picked { get; set; }

        public override string ToString() => Verb + " " + What + " " + Name;
    }

    /// <summary>What the update is between, for its header.</summary>
    public sealed class SchemaUpdate
    {
        public string SourceServer { get; set; } = "";
        public string SourceDatabase { get; set; } = "";
        public string TargetServer { get; set; } = "";
        public string TargetDatabase { get; set; } = "";
        public DateTime When { get; set; } = DateTime.Now;

        /// <summary>The differences picked, as DacFx names them ([dbo].[Orders]).</summary>
        public ICollection<string> Picked { get; set; } = new List<string>();
    }

    /// <summary>
    /// Turns DacFx's update script (made for SQLCMD mode: :setvar, $(DatabaseName), :on error exit) into one that
    /// runs in a plain query window and still stops at the first error: everything in one transaction with
    /// XACT_ABORT, a check after each statement that turns execution off (SET NOEXEC ON) once something failed,
    /// and a last batch that says whether it worked. A header lists what it does, marking what was not picked
    /// (procedures dropped and re-created around a table type, views refreshed...).
    /// </summary>
    public static class SchemaUpdateScript
    {
        private const string Guard = "IF @@ERROR <> 0 SET NOEXEC ON;";

        private static readonly Regex GoLine = new Regex(@"^\s*GO\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex SetVar = new Regex(@"^\s*:setvar\s+(\w+)\s+""(.*)""\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex Variable = new Regex(@"\$\((\w+)\)");
        private static readonly Regex Print = new Regex(@"^PRINT\s+N'((?:[^']|'')*)';?$", RegexOptions.IgnoreCase);
        private static readonly Regex Announce = new Regex(@"^(Dropping|Creating|Altering|Refreshing|Renaming|Starting rebuilding)\s+(.*?)\.\.\.$");
        private static readonly Regex QualifiedName = new Regex(@"\[(?:[^\]]|\]\])*\](?:\.\[(?:[^\]]|\]\])*\])*");
        private static readonly Regex AlterTable = new Regex(@"^\s*ALTER\s+TABLE\s+(\[(?:[^\]]|\]\])*\](?:\.\[(?:[^\]]|\]\])*\])*)", RegexOptions.IgnoreCase);
        private static readonly Regex Use = new Regex(@"^USE\s+\[(?:[^\]]|\]\])*\];?$", RegexOptions.IgnoreCase);

        /// <summary>Statements SQL Server will not run inside a transaction.</summary>
        private static readonly Regex NotTransactional = new Regex(
            @"\b(ALTER\s+DATABASE|CREATE\s+DATABASE|(CREATE|ALTER|DROP)\s+FULLTEXT\s+(INDEX|CATALOG|STOPLIST)|BACKUP\s+(DATABASE|LOG)|RESTORE\s+(DATABASE|LOG)|MEMORY_OPTIMIZED\s*=\s*ON)\b",
            RegexOptions.IgnoreCase);

        /// <summary>The batches of a script (between GO lines), without the blank lines around each.</summary>
        public static List<string> Batches(string script)
        {
            var batches = new List<string>();
            var current = new List<string>();
            foreach (var line in Lines(script))
            {
                if (GoLine.IsMatch(line))
                {
                    Add(batches, current);
                    current = new List<string>();
                }
                else current.Add(line);
            }
            Add(batches, current);
            return batches;
        }

        private static IEnumerable<string> Lines(string text) =>
            (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        private static void Add(List<string> batches, List<string> lines)
        {
            int start = 0, end = lines.Count;
            while (start < end && lines[start].Trim().Length == 0) start++;
            while (end > start && lines[end - 1].Trim().Length == 0) end--;
            if (end > start) batches.Add(string.Join("\n", lines.Skip(start).Take(end - start)));
        }

        /// <summary>
        /// DacFx's script without what only SQLCMD mode understands (its :setvar values filled in), its header
        /// comment and its closing "Update complete": the batches to run, in order.
        /// </summary>
        public static List<string> Clean(string dacScript)
        {
            var batches = Batches(dacScript);
            var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var kept = new List<string>();
            foreach (var batch in batches)
            {
                var lines = batch.Split('\n').ToList();
                foreach (var line in lines)
                {
                    var m = SetVar.Match(line);
                    if (m.Success) variables[m.Groups[1].Value] = m.Groups[2].Value;
                }
                var rest = lines.Where(l => !l.TrimStart().StartsWith(":", StringComparison.Ordinal)).ToList();
                string text = string.Join("\n", rest).Trim('\n');
                if (text.Trim().Length == 0) continue;
                if (IsCommentOnly(text) && (text.Contains("Deployment script for") || text.IndexOf("SQLCMD", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (text.Contains("__IsSqlCmdEnabled")) continue;
                if (Regex.IsMatch(text.Trim(), @"^PRINT\s+N'Update complete\.';?$", RegexOptions.IgnoreCase)) continue;
                kept.Add(text);
            }
            var result = new List<string>();
            bool used = false;
            foreach (var batch in kept)
            {
                string text = Variable.Replace(batch, m => variables.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);
                if (Use.IsMatch(text.Trim()))
                {
                    // Once is enough: DacFx says it again before checking constraints, on the same database.
                    if (used) continue;
                    used = true;
                }
                result.Add(text);
            }
            return result;
        }

        private static bool IsCommentOnly(string text)
        {
            string t = text.Trim();
            return t.StartsWith("/*", StringComparison.Ordinal) && t.EndsWith("*/", StringComparison.Ordinal) && t.IndexOf("*/", StringComparison.Ordinal) == t.Length - 2;
        }

        /// <summary>The steps DacFx announces in its script, each marked whether it is (part of) something picked.</summary>
        public static List<SchemaOperation> Operations(IList<string> batches, ICollection<string> picked)
        {
            var names = new HashSet<string>(picked ?? new string[0], StringComparer.OrdinalIgnoreCase);
            var operations = new List<SchemaOperation>();
            for (int i = 0; i < batches.Count; i++)
            {
                var p = Print.Match(batches[i].Trim());
                if (!p.Success) continue;
                var a = Announce.Match(p.Groups[1].Value.Replace("''", "'"));
                if (!a.Success) continue;
                string rest = a.Groups[2].Value;
                var name = QualifiedName.Match(rest);
                if (!name.Success) continue;
                string what = rest.Substring(0, name.Index).Trim();
                if (what.EndsWith(" unnamed constraint on", StringComparison.OrdinalIgnoreCase))
                    what = what.Substring(0, what.Length - " unnamed constraint on".Length) + " on";
                var op = new SchemaOperation
                {
                    Verb = Verb(a.Groups[1].Value),
                    What = what.ToLowerInvariant(),
                    Name = name.Value,
                };
                if (i + 1 < batches.Count)
                {
                    var t = AlterTable.Match(batches[i + 1]);
                    if (t.Success) op.Table = t.Groups[1].Value;
                }
                // A constraint or index is part of its table: [Sales].[Orders].[IX_Orders_Customer], or ALTER TABLE [Sales].[Orders].
                op.Picked = op.Verb != "Refresh" && (names.Contains(op.Name) || (op.Table != null && names.Contains(op.Table))
                    || names.Any(n => op.Name.StartsWith(n + ".", StringComparison.OrdinalIgnoreCase)));
                operations.Add(op);
            }
            return operations;
        }

        private static string Verb(string announced)
        {
            switch (announced)
            {
                case "Dropping": return "Drop";
                case "Creating": return "Create";
                case "Altering": return "Alter";
                case "Refreshing": return "Refresh";
                case "Renaming": return "Rename";
                default: return "Rebuild";
            }
        }

        /// <summary>The script to review and run: see the class.</summary>
        public static string Make(string dacScript, SchemaUpdate update)
        {
            var batches = Clean(dacScript);
            var operations = Operations(batches, update.Picked);
            bool transactional = !batches.Any(b => NotTransactional.IsMatch(b));
            var sb = new StringBuilder();

            sb.Append("-- Makes ").Append(Bracket(update.TargetDatabase)).Append(" on ").Append(update.TargetServer)
              .Append(" match ").Append(Bracket(update.SourceDatabase)).Append(" on ").Append(update.SourceServer).Append(".\n");
            sb.Append("-- Made by Quill's Compare Schemas on ").Append(update.When.ToString("g", CultureInfo.CurrentCulture)).Append(". Review it, then run it.\n");
            sb.Append(transactional
                ? "-- One transaction: it stops at the first error and leaves the database as it was.\n"
                : "-- Not in a transaction (it has statements SQL Server will not run in one): it stops at the first error, but what ran before it stays.\n");
            if (operations.Count > 0)
            {
                sb.Append("--\n-- What it does:\n");
                var lines = operations.Select(o => Describe(o)).ToList();
                int width = Math.Min(80, lines.Max(l => l.Length));
                bool anyAdded = false;
                for (int i = 0; i < operations.Count; i++)
                {
                    sb.Append("--   ").Append(operations[i].Picked ? lines[i] : lines[i].PadRight(width) + "  *").Append('\n');
                    if (!operations[i].Picked) anyAdded = true;
                }
                if (anyAdded) sb.Append("-- * Not picked: DacFx does it because of what was (what uses a changed table type, views on a changed table...).\n");
            }
            sb.Append('\n');

            // SET options before USE; USE before the transaction.
            int useIndex = batches.FindIndex(b => Use.IsMatch(b.Trim()));
            int bodyStart = 0;
            if (useIndex >= 0)
            {
                for (int i = 0; i <= useIndex; i++) Batch(sb, batches[i]);
                Batch(sb, Guard);
                bodyStart = useIndex + 1;
            }
            if (transactional) Batch(sb, "SET XACT_ABORT ON;\nBEGIN TRANSACTION;");

            for (int i = bodyStart; i < batches.Count; i++)
            {
                bool print = Print.IsMatch(batches[i].Trim());
                if (print) sb.Append('\n');
                Batch(sb, batches[i]);
                if (!print) Batch(sb, Guard);
            }

            sb.Append('\n');
            if (transactional) Batch(sb, "COMMIT TRANSACTION;");
            // When execution was turned off, @Success was never set: what ran is rolled back and it says so.
            Batch(sb,
                "DECLARE @Success bit;\n" +
                "SET @Success = 1;\n" +
                "SET NOEXEC OFF;\n" +
                "IF @Success = 1\n" +
                "    PRINT N'The update succeeded.';\n" +
                "ELSE\n" +
                "BEGIN\n" +
                "    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;\n" +
                (transactional
                    ? "    PRINT N'The update failed: the database is as it was. The first error is the cause; any after it are from the steps it skipped.';\n"
                    : "    PRINT N'The update failed: what ran before the error stays. The first error is the cause; any after it are from the steps it skipped.';\n") +
                "END");
            return sb.ToString();
        }

        private static string Describe(SchemaOperation o)
        {
            string text = o.Verb + " " + o.What + " " + o.Name;
            if (o.Verb == "Rebuild") text += " (keeps its rows)";
            return text;
        }

        private static void Batch(StringBuilder sb, string batch) => sb.Append(batch).Append("\nGO\n");

        private static string Bracket(string name) => "[" + (name ?? "").Replace("]", "]]") + "]";
    }
}

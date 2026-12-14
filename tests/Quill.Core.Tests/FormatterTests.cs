using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class FormatterTests
    {
        private static readonly QuillEngine Engine = new QuillEngine(new QuillSettings(), TestProfiles.Ian());
        private const string ExpectedMarker = "-- @expected";

        // ---------------------------------------------------------------- golden cases

        public static IEnumerable<object[]> Cases() =>
            Directory.GetFiles(TestPaths.Golden("cases"), "*.sql").OrderBy(f => f).Select(f => new object[] { Path.GetFileName(f) });

        /// <summary>Each case file holds the input, a "-- @expected" line, then the expected output.</summary>
        [Theory]
        [MemberData(nameof(Cases))]
        public void Golden(string file)
        {
            var text = TestPaths.Lf(File.ReadAllText(TestPaths.Golden("cases", file)));
            int at = text.IndexOf("\n" + ExpectedMarker + "\n", StringComparison.Ordinal);
            Assert.True(at >= 0, "missing " + ExpectedMarker);
            var input = text.Substring(0, at + 1);
            var expected = text.Substring(at + ExpectedMarker.Length + 2);

            var result = Engine.FormatDocument(input);
            Assert.True(result.Success, result.Message);
            Assert.Equal(expected, result.ApplyTo(input));

            // Formatting is idempotent.
            Assert.False(Engine.FormatDocument(expected).Changed, "expected output is not a fixed point");
        }

        /// <summary>
        /// SQL Complete's own output (saved under tests/golden/private, which git ignores) must come
        /// back unchanged: Quill should agree with SQL Complete on code it already formatted.
        /// </summary>
        [Fact]
        public void SqlCompleteOutputIsAFixedPoint()
        {
            var dir = TestPaths.Golden("private");
            if (!Directory.Exists(dir)) return;
            var failures = new List<string>();
            foreach (var file in Directory.GetFiles(dir, "*.sql"))
            {
                var input = File.ReadAllText(file);
                var result = Engine.FormatDocument(input);
                if (result.Changed) failures.Add(Path.GetFileName(file) + ": " + FirstDifference(input, result.ApplyTo(input)));
            }
            Assert.True(failures.Count == 0, string.Join("\n\n", failures));
        }

        /// <summary>Set QUILL_CORPUS to a folder of .sql files to check that all of them format safely and idempotently.</summary>
        [Fact]
        public void CorpusFormatsIdempotently()
        {
            var dir = Environment.GetEnvironmentVariable("QUILL_CORPUS");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var failures = new List<string>();
            foreach (var file in Directory.GetFiles(dir, "*.sql", SearchOption.AllDirectories))
            {
                var input = File.ReadAllText(file);
                var once = Engine.FormatDocument(input);
                if (once.Diagnostics.Any(d => d.Message.StartsWith("Formatter self-check")))
                {
                    failures.Add(file + ": " + once.Message);
                    continue;
                }
                var formatted = once.ApplyTo(input);
                var twice = Engine.FormatDocument(formatted);
                if (twice.Changed) failures.Add(file + ": not idempotent: " + FirstDifference(formatted, twice.ApplyTo(formatted)));
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures));
        }

        private static string FirstDifference(string a, string b)
        {
            var la = TestPaths.Lf(a).Split('\n');
            var lb = TestPaths.Lf(b).Split('\n');
            for (int i = 0; i < Math.Max(la.Length, lb.Length); i++)
            {
                var x = i < la.Length ? la[i] : "<end>";
                var y = i < lb.Length ? lb[i] : "<end>";
                if (x != y) return $"line {i + 1}\n  expected: {Show(x)}\n  quill:    {Show(y)}";
            }
            return "(whitespace only)";
        }

        private static string Show(string s) => s.Replace("\t", "\\t");

        // ---------------------------------------------------------------- ranges

        private const string Proc = "create procedure dbo.P @a int as\nbegin\n    SET NOCOUNT ON;\n    IF @a = 1 BEGIN\n      select x, y from dbo.T where z = 1\n      UPDATE dbo.T SET x = 1 WHERE y = 2\n    END\n    select   1\nend\n";

        [Fact]
        public void CursorFormatsOnlyTheInnermostStatement()
        {
            int at = Proc.IndexOf("select x", StringComparison.Ordinal) + 3;
            var r = Engine.FormatStatementAt(Proc, at);
            var output = r.ApplyTo(Proc);
            Assert.Contains("\t\tselect\n\t\t\tx\n\t\t\t,y\n\t\tfrom\n", output);
            Assert.Contains("      UPDATE dbo.T SET x = 1 WHERE y = 2\n", output); // untouched
            Assert.Contains("    SET NOCOUNT ON;\n", output);
            Assert.Equal("Formatted 1 statement", r.Message);
        }

        [Fact]
        public void LineRangeFormatsTheStatementsItCovers()
        {
            int start = Proc.IndexOf("      select x", StringComparison.Ordinal);
            int end = Proc.IndexOf("    END", StringComparison.Ordinal);
            var r = Engine.FormatRange(Proc, start, end - start);
            var output = r.ApplyTo(Proc);
            Assert.Equal("Formatted 2 statements", r.Message);
            Assert.Contains("\t\tupdate dbo.T\n\t\tset\n", output);
            Assert.Contains("    IF @a = 1 BEGIN\n", output); // the IF itself is untouched
        }

        [Fact]
        public void CursorOnBlankLineDoesNothing()
        {
            var sql = "select 1\n\n\nselect 2\n";
            var r = Engine.FormatStatementAt(sql, sql.IndexOf("\n\n", StringComparison.Ordinal) + 1);
            Assert.False(r.Changed);
        }

        [Fact]
        public void ParagraphFallbackWhenBatchHasSyntaxError()
        {
            var sql = "select a, b from t where x = 1\n\nselect from where\n";
            var r = Engine.FormatStatementAt(sql, 3);
            Assert.True(r.Changed);
            Assert.StartsWith("select\n\ta\n\t,b\nfrom\n", r.ApplyTo(sql));
            Assert.EndsWith("\n\nselect from where\n", r.ApplyTo(sql));
        }

        [Fact]
        public void SyntaxErrorBatchIsSkippedButOthersAreFormatted()
        {
            var sql = "select a, b from t\nGO\nselect from where\n";
            var r = Engine.FormatDocument(sql);
            var output = r.ApplyTo(sql);
            Assert.StartsWith("select\n\ta\n\t,b\nfrom\n\tt\nGO\n", output);
            Assert.Contains("select from where", output);
            Assert.NotEmpty(r.Diagnostics);
        }

        [Fact]
        public void CrLfIsPreserved()
        {
            var sql = "select a, b from t\r\n";
            Assert.Equal("select\r\n\ta\r\n\t,b\r\nfrom\r\n\tt\r\n", Engine.FormatDocument(sql).ApplyTo(sql));
        }

        [Fact]
        public void CaretStaysOnItsToken()
        {
            var sql = "select a, bbb from t";
            int caret = sql.IndexOf("bbb", StringComparison.Ordinal) + 1;
            var r = Engine.FormatDocument(sql);
            var output = r.ApplyTo(sql);
            int mapped = r.MapOffset(caret);
            Assert.Equal("bb from", output.Substring(mapped, 2) + output.Substring(mapped + 2, 5).Replace("\n", " ").Replace("\t", ""));
        }

        // ---------------------------------------------------------------- profiles

        [Fact]
        public void ShippedIanProfileIsLowerCaseLeadingCommas()
        {
            var ian = Json.JsonBinder.Read<FormatProfile>(File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "profiles", "Ian.json")));
            Assert.Equal("Ian", ian.Name);
            ian.Name = "Default";
            ian.Description = "";
            Assert.Equal(Json.JsonBinder.Write(FormatProfile.LowerCaseLeadingCommas()), Json.JsonBinder.Write(ian));
        }

        [Fact]
        public void BuiltInDefaults_UpperCaseTrailingCommasSpaces()
        {
            var r = new QuillEngine(new QuillSettings(), new FormatProfile()).FormatDocument("select a, count(*) as n, cast(b as varchar(10)) as b from dbo.T where x = 1 group by a, b");
            Assert.True(r.Changed, r.Message);
            Assert.Equal(DefaultsExpected, TestPaths.Lf(r.ApplyTo("select a, count(*) as n, cast(b as varchar(10)) as b from dbo.T where x = 1 group by a, b")));
        }

        private const string DefaultsExpected = "SELECT\n    a,\n    COUNT(*) AS n,\n    CAST(b AS VARCHAR(10)) AS b\nFROM\n    dbo.T\nWHERE\n    x = 1\nGROUP BY\n    a,\n    b";

        [Fact]
        public void UpperCaseProfileChangesKeywordCase()
        {
            var p = TestProfiles.Ian();
            p.TextCase.Keyword = CaseStyle.Upper;
            p.TextCase.BuiltinFunction = CaseStyle.Upper;
            var e = new QuillEngine(new QuillSettings(), p);
            var sql = "select count(*) from t";
            Assert.Equal("SELECT\n\tCOUNT(*)\nFROM\n\tt", e.FormatDocument(sql).ApplyTo(sql));
        }
    }
}

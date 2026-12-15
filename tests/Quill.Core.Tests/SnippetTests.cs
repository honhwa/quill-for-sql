using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Quill.Core.Completion;
using Quill.Core.Json;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class SnippetTests
    {
        private static readonly CompletionSettings Settings = new CompletionSettings();
        private static readonly CompletionEngine Engine =
            new CompletionEngine(Settings, TestProfiles.LowerCaseLeadingCommas(), 170, null, SnippetLibrary.CreateDefaults());

        private static CompletionList At(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.True(caret >= 0, "no caret marker");
            return Engine.Complete(textWithCaret.Remove(caret, 1), caret, null);
        }

        private static List<CompletionItem> Snippets(CompletionList list) => list.Items.Where(i => i.Kind == CompletionKind.Snippet).ToList();

        private static List<string> SnippetLabels(string textWithCaret) => Snippets(At(textWithCaret)).Select(i => i.Label).ToList();

        private static SnippetExpansion Expand(string body, string text = "", int start = 0, int length = 0, FormatProfile profile = null, string selected = null, bool recase = false) =>
            SnippetExpander.Expand(new Snippet("x", "", body), text, start, length, profile ?? TestProfiles.LowerCaseLeadingCommas(), selected, recase);

        // ---------------------------------------------------------------- built-in set

        [Fact]
        public void Defaults_UniqueAndComplete()
        {
            var all = SnippetLibrary.CreateDefaults();
            Assert.True(all.Count >= 30);
            Assert.Equal(all.Count, all.Select(s => s.Shortcut).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var s in all)
            {
                Assert.False(string.IsNullOrWhiteSpace(s.Shortcut));
                Assert.False(string.IsNullOrWhiteSpace(s.Description), s.Shortcut);
                Assert.False(string.IsNullOrWhiteSpace(s.Body), s.Shortcut);
                Assert.NotNull(SnippetExpander.Expand(s, "", 0, 0, TestProfiles.LowerCaseLeadingCommas()));
            }
            // SQL Complete's default shortcut names.
            foreach (var name in new[] { "ssf", "selt", "SelCount", "bt", "rt", "Begin", "Tran", "Cursor", "If", "While", "CreateProcedure", "CreateTable", "DropTable", "InsertInto", "DeleteFrom" })
                Assert.Contains(all, s => s.Shortcut == name);
        }

        [Fact]
        public void Defaults_LowerCaseKeywords()
        {
            var upper = new Regex(@"\b(SELECT|FROM|WHERE|INSERT|UPDATE|DELETE|BEGIN|END|CREATE|DROP|TABLE|DECLARE|TRANSACTION)\b");
            foreach (var s in SnippetLibrary.CreateDefaults())
                Assert.False(upper.IsMatch(s.Body), s.Shortcut);
        }

        [Theory]
        [InlineData("select * from $table$", "SELECT * FROM table")]
        [InlineData("select count(*) from $table$ where $end$", "SELECT COUNT(*) FROM table WHERE ")]
        [InlineData("declare @$name$ $type:int$ = getdate();", "DECLARE @name int = GETDATE();")]
        [InlineData("select cast($expr$ as varchar(10)) as $alias:total$", "SELECT CAST(expr AS VARCHAR(10)) AS total")]
        [InlineData("print 'select from'; -- select", "PRINT 'select from'; -- select")]
        [InlineData("begin tran\n\t$end$\ncommit", "BEGIN TRAN\n    \nCOMMIT")]
        public void Expansion_FollowsTheProfileCase(string body, string expected)
        {
            var e = Expand(body, profile: new FormatProfile(), recase: true);
            Assert.Equal(expected, e.NewText.Replace("\r\n", "\n"));
        }

        [Fact]
        public void Expansion_AsWrittenWhenTypingCaseIsOff()
        {
            Assert.Equal("select * from table", Expand("select * from $table$", profile: new FormatProfile()).NewText);
        }

        [Fact]
        public void Expansion_FieldsAndSelectionKeepTheirCase()
        {
            var e = Expand("select $columns:id$ from $table$ where $selected$", profile: new FormatProfile(), selected: "name = 'select'", recase: true);
            Assert.Equal("SELECT id FROM table WHERE name = 'select'", e.NewText);
            Assert.Equal("id", e.NewText.Substring(e.Fields[0].Start, e.Fields[0].Length));
        }

        // ---------------------------------------------------------------- snippets.json

        [Fact]
        public void File_RoundTrip()
        {
            var defaults = SnippetLibrary.CreateDefaults();
            string json = SnippetFile.Write(defaults);
            Assert.StartsWith("// ", json);
            Assert.Contains("\"snippets\": [", json);
            // Multi-line bodies are arrays of lines.
            Assert.Contains("\"body\": [\n        \"begin try\",", json);
            var back = SnippetFile.Parse(json);
            Assert.Equal(defaults.Count, back.Count);
            for (int i = 0; i < defaults.Count; i++)
            {
                Assert.Equal(defaults[i].Shortcut, back[i].Shortcut);
                Assert.Equal(defaults[i].Description, back[i].Description);
                Assert.Equal(defaults[i].Body, back[i].Body);
                Assert.Equal(defaults[i].Context, back[i].Context);
            }
        }

        [Fact]
        public void File_HandWritten()
        {
            string json = @"// my snippets
{
  ""snippets"": [
    { ""shortcut"": ""sc"", ""description"": ""customers"", ""body"": ""select * from Sales.Customer as c$end$"" },
    { ""shortcut"": ""blk"", ""body"": [""begin"", ""\t$end$"", ""end""], },
    { ""shortcut"": ""nz"", ""body"": ""isnull($value$, 0)"", ""context"": ""expression"" },
    { ""shortcut"": ""both"", ""body"": ""x"", ""context"": ""any"" },
    { ""description"": ""no shortcut"", ""body"": ""skipped"" },
    { ""shortcut"": ""empty"", ""body"": """" },
  ],
}";
            var list = SnippetFile.Parse(json);
            Assert.Equal(new[] { "sc", "blk", "nz", "both" }, list.Select(s => s.Shortcut).ToArray());
            Assert.Equal("begin\n\t$end$\nend", list[1].Body);
            Assert.Equal("", list[1].Description);
            Assert.Equal(SnippetContext.Statement, list[0].Context);
            Assert.Equal(SnippetContext.Expression, list[2].Context);
            Assert.Equal(SnippetContext.Any, list[3].Context);
        }

        [Fact]
        public void File_BadJsonThrows()
        {
            Assert.Throws<JsonException>(() => SnippetFile.Parse("{ \"snippets\": [ { \"shortcut\": } ] }"));
            Assert.Throws<JsonException>(() => SnippetFile.Parse("{ \"snippets\": 5 }"));
            Assert.Empty(SnippetFile.Parse("{}"));
        }

        [Fact]
        public void Store_EnsureLoadAndReload()
        {
            string dir = Path.Combine(Path.GetTempPath(), "quill-snippet-tests-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SettingsStore(dir);
                // No file yet: the built-in set, no error.
                Assert.Equal(SnippetLibrary.CreateDefaults().Count, store.LoadSnippets().Count);
                Assert.Null(store.LastError);
                Assert.False(File.Exists(store.SnippetsPath));

                string path = store.EnsureSnippetsFile();
                Assert.Equal(Path.Combine(dir, "snippets.json"), path);
                Assert.True(File.Exists(path));
                Assert.Equal(SnippetLibrary.CreateDefaults().Count, store.LoadSnippets().Count);

                File.WriteAllText(path, "{ \"snippets\": [ { \"shortcut\": \"mine\", \"description\": \"d\", \"body\": \"select 1$end$\" } ] }");
                // Ensure does not overwrite an existing file.
                store.EnsureSnippetsFile();
                var engine = QuillEngine.Load(store);
                Assert.Equal(new[] { "mine" }, engine.Snippets.Select(s => s.Shortcut).ToArray());
                Assert.Equal(new[] { "mine" }, engine.Complete("mi", 2, null).Items.Where(i => i.Kind == CompletionKind.Snippet).Select(i => i.Label).ToArray());

                // A broken file: the error is reported and the built-in set is used meanwhile.
                File.WriteAllText(path, "{ \"snippets\": [ ");
                var fallback = store.LoadSnippets();
                Assert.Equal(SnippetLibrary.CreateDefaults().Count, fallback.Count);
                Assert.Contains("snippets.json", store.LastError);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void Settings_CommitSnippetsImmediatelyDefaultsOff()
        {
            Assert.False(new CompletionSettings().CommitSnippetsImmediately);
            string json = JsonBinder.Write(new QuillSettings());
            Assert.Contains("\"commitSnippetsImmediately\": false", json);
            var read = JsonBinder.Read<QuillSettings>("{ \"completion\": { \"commitSnippetsImmediately\": true } }");
            Assert.True(read.Completion.CommitSnippetsImmediately);
        }

        // ---------------------------------------------------------------- expansion

        [Fact]
        public void Expand_PlainBody()
        {
            var e = Expand("select * from $end$", "ssf", 0, 3);
            Assert.Equal("select * from ", e.NewText);
            Assert.Equal(14, e.Caret);
            Assert.Equal(0, e.SelectionLength);
            Assert.Empty(e.Fields);
            Assert.Equal("select * from ", e.ApplyTo("ssf"));
        }

        [Fact]
        public void Expand_NoEndMarkerPutsCaretAtTheEnd()
        {
            var e = Expand("begin transaction", "x\nbt", 2, 2);
            Assert.Equal("x\nbegin transaction", e.ApplyTo("x\nbt"));
            Assert.Equal(2 + "begin transaction".Length, e.Caret);
        }

        [Fact]
        public void Expand_FirstPlaceholderIsSelected()
        {
            var e = Expand("select top $count:1000$ * from $end$", "selt", 0, 4);
            Assert.Equal("select top 1000 * from ", e.NewText);
            Assert.Equal("select top ".Length, e.Caret);
            Assert.Equal(4, e.SelectionLength);
            Assert.Equal("select top 1000 * from ".Length, e.End);
            Assert.Single(e.Fields);
            Assert.Equal("count", e.Fields[0].Name);
        }

        [Fact]
        public void Expand_PlaceholdersInDocumentOffsets()
        {
            string text = "use Shop;\nuu";
            var e = Expand("update $table$\nset $column$ = $value$\nwhere $end$", text, 10, 2);
            Assert.Equal("use Shop;\nupdate table\nset column = value\nwhere ", e.ApplyTo(text));
            Assert.Equal(new[] { "table", "column", "value" }, e.Fields.Select(f => f.Name).ToArray());
            string result = e.ApplyTo(text);
            foreach (var f in e.Fields) Assert.Equal(f.Name, result.Substring(f.Start, f.Length));
            Assert.Equal(result.Length, e.End);
            Assert.Equal(e.Fields[0].Start, e.Caret);
        }

        [Fact]
        public void Expand_RepeatedNamesShareTheirDefault()
        {
            var e = Expand("declare $cursor$ cursor for select 1;\nopen $cursor:cur$;", "", 0, 0);
            Assert.Equal("declare cur cursor for select 1;\r\nopen cur;", e.NewText);
            Assert.Equal(2, e.Fields.Count);
            Assert.All(e.Fields, f => Assert.Equal("cursor", f.Name));
            Assert.Equal(new[] { "cursor" }, SnippetExpander.FieldNames(new Snippet("c", "", "$cursor$ $cursor$")).ToArray());
        }

        [Fact]
        public void Expand_FollowsLineIndentAndProfileIndentUnit()
        {
            var spaces = TestProfiles.LowerCaseLeadingCommas();
            spaces.Text.UseTabs = false;
            spaces.Text.IndentSize = 4;
            string text = "begin\n\t\tTran";
            var e = Expand("begin try\n\t$end$\n\n\tthrow;\nend try", text, 8, 4, spaces);
            // First line goes where the shortcut was; the others get the line's indent plus 4 spaces per body tab;
            // the blank body line stays empty; the $end$ line keeps its indent for the caret.
            Assert.Equal("begin\n\t\tbegin try\n\t\t    \n\n\t\t    throw;\n\t\tend try", e.ApplyTo(text));
            Assert.Equal("begin\n\t\tbegin try\n\t\t    ".Length, e.Caret);
        }

        [Fact]
        public void Expand_TabsProfile()
        {
            var e = Expand("begin\n\t$end$\nend", "    x", 4, 1);
            Assert.Equal("    begin\r\n    \t\r\n    end", e.ApplyTo("    x"));
        }

        [Fact]
        public void Expand_DocumentNewlineStyle()
        {
            Assert.Equal("a\nb", Expand("a\nb", "x\ny", 0, 0).NewText);
            Assert.Equal("a\r\nb", Expand("a\nb", "x\r\ny", 0, 0).NewText);
            Assert.Equal("a\r\nb", Expand("a\r\nb", "", 0, 0).NewText);
        }

        [Fact]
        public void Expand_SelectedText()
        {
            var e = Expand("begin\n\t$selected$$end$\nend", "\nx", 1, 1, selected: "select 1;\r\nselect 2;");
            Assert.Equal("\nbegin\n\tselect 1;\n\tselect 2;\nend", e.ApplyTo("\nx"));
            Assert.Equal("\nbegin\n\tselect 1;\n\tselect 2;".Length, e.Caret);
            Assert.Equal("begin\r\n\t\r\nend", Expand("begin\n\t$SELECTED$\nend").NewText);
        }

        [Fact]
        public void Expand_DollarsThatAreNotMarkers()
        {
            var e = Expand("select $$1, $action, $5, @$var$, #$t:tmp$ $CARET$", "", 0, 0);
            Assert.Equal("select $1, $action, $5, @var, #tmp ", e.NewText);
            Assert.Equal(new[] { "var", "t" }, e.Fields.Select(f => f.Name).ToArray());
            Assert.Equal(e.NewText.Length, e.End);
        }

        // ---------------------------------------------------------------- completion list

        [Fact]
        public void List_StatementStartOffersSnippets()
        {
            var list = At("ss|");
            var ssf = Snippets(list).Single(i => i.Label == "ssf");
            Assert.Equal("ssf", ssf.FilterText);
            Assert.Equal("select\r\n\t*\r\nfrom\r\n\t", ssf.InsertText);
            Assert.Equal(ssf.InsertText.Length, ssf.CaretOffset);
            Assert.NotNull(ssf.Snippet);
            Assert.StartsWith("SELECT * FROM\n\nselect", ssf.Description);
            // Statement keywords are still there.
            Assert.Contains(list.Items, i => i.Kind == CompletionKind.Keyword && i.Label == "select");
        }

        [Fact]
        public void List_InsertTextFollowsTheLine()
        {
            var item = Snippets(At("if @x = 1\nbegin\n\tTran|\nend")).Single(i => i.Label == "Tran");
            Assert.StartsWith("begin try\n\t\tbegin transaction;\n\n\t\t\n", item.InsertText);
            Assert.EndsWith("\n\tend catch;", item.InsertText);
        }

        [Fact]
        public void List_ExactShortcutFirstButKeywordsWinTies()
        {
            var sorted = CompletionMatcher.FilterAndSort(At("ssf|").Items, "ssf", Settings);
            Assert.Equal(CompletionKind.Snippet, sorted[0].Kind);
            Assert.Equal("ssf", sorted[0].Label);

            var ifs = CompletionMatcher.FilterAndSort(At("if|").Items, "if", Settings);
            Assert.Equal(CompletionKind.Keyword, ifs[0].Kind);
            Assert.Equal("If", ifs[1].Label);

            // Camel humps reach the long names.
            var cp = CompletionMatcher.FilterAndSort(At("cp|").Items, "cp", Settings);
            Assert.Contains(cp, i => i.Label == "CreateProcedure");
        }

        [Theory]
        [InlineData("begin\n\tss|")]
        [InlineData("if @x = 1\nbegin\n\tselect 1\nend\nss|")]
        [InlineData("begin try ss|")]
        [InlineData("begin try\n\tselect 1;\nend try\nbegin catch ss|")]
        [InlineData("if @x = 1 select 1 else ss|")]
        [InlineData("declare @x int\nss|")]
        [InlineData("select 1\nss|")]
        [InlineData("select a from t where b = 1\n\tand c is null\nss|")]
        [InlineData("select a from t order by a desc\nss|")]
        [InlineData("set nocount on\nss|")]
        [InlineData("begin tran\nss|")]
        [InlineData("select * from Sales.Customer c\nss|")]
        [InlineData("create table t (a int)\nss|")]
        [InlineData("create procedure p as\nss|")]
        [InlineData("create procedure p\n\t@a int\nas\nbegin\n\tss|")]
        [InlineData("select 1;\nss|")]
        public void List_StatementPositions(string text)
        {
            Assert.Contains("ssf", SnippetLabels(text));
        }

        [Theory]
        [InlineData("begin tr|")]
        [InlineData("select ss|")]
        [InlineData("select a,\n\tss|")]
        [InlineData("select top 10\n\tss|")]
        [InlineData("select * from ss|")]
        [InlineData("select * from t as\nss|")]
        [InlineData("select c.ss| from Sales.Customer c")]
        [InlineData("select * from t where a in (\n\tss|")]
        [InlineData("create procedure p\n\t@a int\nss|")]
        [InlineData("alter table t\nss|")]
        [InlineData("declare @x int,\n\tss|")]
        [InlineData("exec p @ss|")]
        [InlineData("select [ss|")]
        [InlineData("-- ss|")]
        [InlineData("select 'ss|'")]
        public void List_NotWhereAStatementCannotStart(string text)
        {
            Assert.DoesNotContain(Snippets(At(text)), i => i.Snippet.Context == SnippetContext.Statement);
        }

        [Fact]
        public void List_ExpressionSnippetsInExpressions()
        {
            Assert.Contains("Case", SnippetLabels("select ca| from Sales.Customer c"));
            Assert.Contains("RowNumber", SnippetLabels("select a, row| from t"));
            Assert.DoesNotContain("Case", SnippetLabels("ca|"));
            Assert.DoesNotContain("ssf", SnippetLabels("select ss| from t"));
            // After an operand only operators and keywords fit.
            Assert.DoesNotContain("Case", SnippetLabels("select a ca| from t"));
        }

        [Fact]
        public void List_AnyContextSnippet()
        {
            var engine = new CompletionEngine(Settings, TestProfiles.LowerCaseLeadingCommas(), 170, null, new[] { new Snippet("nz", "isnull", "isnull($v$, 0)", SnippetContext.Any) });
            Assert.Contains(engine.Complete("nz", 2, null).Items, i => i.Label == "nz");
            Assert.Contains(engine.Complete("select nz", 9, null).Items, i => i.Label == "nz");
        }

        [Fact]
        public void List_KeywordsAfterBlockBegin()
        {
            // Statement keywords used to be missing right after BEGIN on its own line.
            var list = At("begin\n\tsel|");
            Assert.Contains(list.Items, i => i.Kind == CompletionKind.Keyword && i.Label == "select");
            Assert.DoesNotContain(At("begin tr|").Items, i => i.Kind == CompletionKind.Keyword);
        }

        [Fact]
        public void List_NoSnippetsWhenNoneGiven()
        {
            var engine = new CompletionEngine(Settings, TestProfiles.LowerCaseLeadingCommas(), 170);
            Assert.DoesNotContain(engine.Complete("ss", 2, null).Items, i => i.Kind == CompletionKind.Snippet);
            // QuillEngine without a snippet list uses the built-in set.
            var quill = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
            Assert.Contains(quill.Complete("ss", 2, null).Items, i => i.Kind == CompletionKind.Snippet && i.Label == "ssf");
            var none = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas(), new List<Snippet>());
            Assert.DoesNotContain(none.Complete("ss", 2, null).Items, i => i.Kind == CompletionKind.Snippet);
        }

        // ---------------------------------------------------------------- Tab right after a shortcut

        [Fact]
        public void AtCaret_ExpandsCompleteShortcuts()
        {
            var quill = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
            var e = quill.ExpandSnippetAtCaret("ssf", 3);
            Assert.NotNull(e);
            Assert.Equal("select\r\n\t*\r\nfrom\r\n\t", e.ApplyTo("ssf"));

            string text = "select 1;\r\nselt";
            var top = quill.ExpandSnippetAtCaret(text, text.Length);
            Assert.Equal("select 1;\r\nselect top 1000 * from ", top.ApplyTo(text));
            Assert.Equal(4, top.SelectionLength);

            // Case-insensitive, exact case preferred.
            Assert.NotNull(quill.ExpandSnippetAtCaret("SSF", 3));
            Assert.NotNull(quill.ExpandSnippetAtCaret("ssf x", 3));
        }

        [Theory]
        [InlineData("ssfx", 4)]
        [InlineData("ssf", 2)]
        [InlineData("ss", 2)]
        [InlineData("select ssf", 10)]
        [InlineData("-- ssf", 6)]
        [InlineData("select * from ssf", 17)]
        [InlineData("", 0)]
        public void AtCaret_NothingElse(string text, int caret)
        {
            var quill = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
            Assert.Null(quill.ExpandSnippetAtCaret(text, caret));
        }

        // ---------------------------------------------------------------- importing .snippet files

        [Fact]
        public void Import_SqlCompleteSnippet()
        {
            string xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<CodeSnippets>
  <CodeSnippet Format=""1.0.0"">
    <Header>
      <Title>OrdersByCustomer</Title>
      <Shortcut>obc</Shortcut>
      <Description>Orders of one customer</Description>
    </Header>
    <Snippet>
      <Declarations>
        <Literal><ID>schema</ID><Default>Sales</Default></Literal>
        <Literal><ID>customer_id</ID><Default>customer_id</Default></Literal>
      </Declarations>
      <Code Language=""SQL Server""><![CDATA[SELECT *
FROM $schema$.SalesOrderHeader
WHERE CustomerID = $customer_id$
	AND $schema$ = $$x
$CARET$
]]></Code>
    </Snippet>
  </CodeSnippet>
</CodeSnippets>";
            var s = Assert.Single(SnippetImporter.Import(xml));
            Assert.Equal("obc", s.Shortcut);
            Assert.Equal("Orders of one customer", s.Description);
            Assert.Equal("SELECT *\nFROM $schema:Sales$.SalesOrderHeader\nWHERE CustomerID = $customer_id$\n\tAND $schema$ = $$x\n$end$", s.Body);
            var e = SnippetExpander.Expand(s, "", 0, 0, TestProfiles.LowerCaseLeadingCommas());
            Assert.Equal("SELECT *\r\nFROM Sales.SalesOrderHeader\r\nWHERE CustomerID = customer_id\r\n\tAND Sales = $x\r\n", e.NewText);
        }

        [Fact]
        public void Import_VisualStudioNamespaceAndTitleAsShortcut()
        {
            string xml = @"<CodeSnippets xmlns=""http://schemas.microsoft.com/VisualStudio/2005/CodeSnippet"">
  <CodeSnippet Format=""1.0.0"">
    <Header><Title>Wrap in tran</Title></Header>
    <Snippet><Code Language=""SQL""><![CDATA[begin tran
$selected$$end$
commit]]></Code></Snippet>
  </CodeSnippet>
  <CodeSnippet Format=""1.0.0"">
    <Header><Title>No code</Title></Header>
  </CodeSnippet>
</CodeSnippets>";
            var s = Assert.Single(SnippetImporter.Import(xml));
            Assert.Equal("Wrapintran", s.Shortcut);
            Assert.Equal("Wrap in tran", s.Description);
            Assert.Equal("begin tran\n$selected$$end$\ncommit", s.Body);
            Assert.Throws<System.Xml.XmlException>(() => SnippetImporter.Import("<CodeSnippets>"));
        }

        [Fact]
        public void Import_MergeReplacesSameShortcut()
        {
            var all = SnippetLibrary.CreateDefaults();
            int count = all.Count;
            int replaced = SnippetImporter.Merge(all, new[] { new Snippet("SSF", "mine", "SELECT * FROM "), new Snippet("zz", "new", "select 1") });
            Assert.Equal(1, replaced);
            Assert.Equal(count + 1, all.Count);
            Assert.Equal("mine", all.Single(s => s.Shortcut == "SSF").Description);
            Assert.DoesNotContain(all, s => s.Shortcut == "ssf");
            Assert.Equal("zz", all.Last().Shortcut);
        }

        [Fact]
        public void Engine_ExpandSnippetForACommittedItem()
        {
            var quill = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
            string text = "begin\n\tTr";
            var item = quill.Complete(text, text.Length, null).Items.First(i => i.Label == "Tran");
            var e = quill.ExpandSnippet(text, 7, 2, item.Snippet);
            Assert.Equal("begin\n\tbegin try\n\t\tbegin transaction;\n\n\t\t", e.ApplyTo(text).Substring(0, e.Caret));
            Assert.Null(quill.ExpandSnippet(text, 0, 0, null));
        }

        [Fact]
        public void BodyFromText_DedentsAndTurnsIndentsIntoTabs()
        {
            string sql = "\r\n    select a,\r\n        b   \r\n\r\n    from t\r\n      where x = 1\r\n\r\n";
            Assert.Equal("select a,\n\tb\n\nfrom t\n  where x = 1", SnippetBody.FromText(sql));
            Assert.Equal("select\n\tb", SnippetBody.FromText("\tselect\n\t\tb"));
            Assert.Equal("select\n\t\tb", SnippetBody.FromText("select\n    b", tabSize: 4, indentSize: 2));
            Assert.Equal("", SnippetBody.FromText(" \r\n "));
        }

        [Fact]
        public void BodyFromText_EscapesOnlyWhatWouldBeAMarker()
        {
            Assert.Equal("output $action, $5, $$id$", SnippetBody.FromText("output $action, $5, $id$"));
            Assert.Equal("select '$$$'", SnippetBody.FromText("select '$$'"));
            // The body expands back to the SQL it came from.
            foreach (var sql in new[] { "output $action, $5, $id$", "select '$$'", "select '$a:b$'" })
            {
                var e = SnippetExpander.Expand(new Snippet("x", "", SnippetBody.FromText(sql)), "x", 0, 1, new FormatProfile());
                Assert.Equal(sql, e.NewText);
            }
        }

        [Theory]
        [InlineData("select * from t", SnippetContext.Statement)]
        [InlineData("  with x as (select 1) select * from x", SnippetContext.Statement)]
        [InlineData("isnull(a, 0)", SnippetContext.Any)]
        [InlineData("case when a = 1 then 'x' end", SnippetContext.Any)]
        public void BodyFromText_GuessesWhereToOffer(string body, SnippetContext context)
        {
            Assert.Equal(context, SnippetBody.GuessContext(body));
        }
    }
}

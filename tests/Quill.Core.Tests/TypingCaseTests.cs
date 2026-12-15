using Quill.Core;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Keyword case while typing (QuillEngine.CaseWordBeforeCaret).</summary>
    public class TypingCaseTests
    {
        private static readonly QuillEngine Upper = Engine(CaseStyle.Upper, CaseStyle.Upper, CaseStyle.Upper);

        private static QuillEngine Engine(CaseStyle keyword, CaseStyle function, CaseStyle type, bool enabled = true)
        {
            var p = TestProfiles.LowerCaseLeadingCommas();
            p.TextCase.Keyword = keyword;
            p.TextCase.BuiltinFunction = function;
            p.TextCase.DataType = type;
            var s = new QuillSettings();
            s.Formatting.FormatWordsWhileTyping = enabled;
            return new QuillEngine(s, p);
        }

        /// <summary>Types the text (the caret goes to the end) and applies the edit, if any.</summary>
        private static string Type(string text, QuillEngine e = null)
        {
            var edit = (e ?? Upper).CaseWordBeforeCaret(text, text.Length);
            return edit.HasValue ? edit.Value.ApplyTo(text) : text;
        }

        [Theory]
        [InlineData("select ", "SELECT ")]
        [InlineData("select a from ", "select a FROM ")]
        [InlineData("select a\n", "select a\n")]
        [InlineData("select 'a' as [x y] from ", "select 'a' as [x y] FROM ")]
        [InlineData("select\n", "SELECT\n")]
        [InlineData("select\r\n", "SELECT\r\n")]
        [InlineData("select\r\n\t", "SELECT\r\n\t")]
        [InlineData("where a = 1 and ", "where a = 1 AND ")]
        [InlineData("exists(", "EXISTS(")]
        [InlineData("select a from t;", "select a from t;")]
        [InlineData("insert into t values(", "insert into t VALUES(")]
        [InlineData("if @a = 1 begin", "if @a = 1 begin")]
        [InlineData("if @a = 1 begin\t", "if @a = 1 BEGIN\t")]
        public void ReservedKeywordsGetKeywordCase(string typed, string expected)
        {
            Assert.Equal(expected, Type(typed));
        }

        [Theory]
        [InlineData("select count(", "select COUNT(")]
        [InlineData("select isnull(", "select ISNULL(")]
        [InlineData("select cast(", "select CAST(")]
        [InlineData("select left(", "select LEFT(")]
        [InlineData("select coalesce (", "select COALESCE (")]
        public void FunctionsBeforeParenGetFunctionCase(string typed, string expected)
        {
            Assert.Equal(expected, Type(typed));
        }

        [Fact]
        public void EachKindUsesItsOwnStyle()
        {
            var e = Engine(CaseStyle.Upper, CaseStyle.Lower, CaseStyle.InitialCaps);
            Assert.Equal("select LEFT ", Type("select left ", e)); // left join
            Assert.Equal("select left(", Type("select LEFT(", e)); // the function
            Assert.Equal("declare @a Int ", Type("declare @a int ", e));
        }

        [Theory]
        [InlineData("declare @a int ", "declare @a INT ")]
        [InlineData("declare @a as int,", "declare @a as INT,")]
        [InlineData("declare @a varchar(", "declare @a VARCHAR(")]
        [InlineData("declare @a varchar(max)", "declare @a varchar(MAX)")]
        [InlineData("select cast(a as int)", "select cast(a as INT)")]
        [InlineData("select convert(varchar,", "select convert(VARCHAR,")]
        [InlineData("create table t (a int,", "create table t (a INT,")]
        [InlineData("create table dbo.t (id int not null, name nvarchar(", "create table dbo.t (id int not null, name NVARCHAR(")]
        [InlineData("declare @t table (a bigint ", "declare @t table (a BIGINT ")]
        [InlineData("alter table t add c datetime2 ", "alter table t add c DATETIME2 ")]
        [InlineData("create function f() returns int ", "create function f() returns INT ")]
        public void TypesInTypePositionsGetTypeCase(string typed, string expected)
        {
            Assert.Equal(expected, Type(typed));
        }

        [Theory]
        [InlineData("set nocount ", "set NOCOUNT ")]
        [InlineData("set xact_abort ", "set XACT_ABORT ")]
        [InlineData("begin try\n", "begin TRY\n")]
        [InlineData("end catch ", "end CATCH ")]
        [InlineData("select * from t cross apply ", "select * from t cross APPLY ")]
        [InlineData("select * from t with (nolock)", "select * from t with (NOLOCK)")]
        [InlineData("select * from t with (nolock, readpast)", "select * from t with (nolock, READPAST)")]
        [InlineData("select a from t for xml ", "select a from t for XML ")]
        [InlineData("select a from t for xml path(", "select a from t for xml PATH(")]
        [InlineData("select row_number() over (partition ", "select row_number() over (PARTITION ")]
        [InlineData("select a from t option (recompile)", "select a from t option (RECOMPILE)")]
        [InlineData("set transaction isolation level read uncommitted;", "set transaction isolation level read UNCOMMITTED;")]
        [InlineData("exec p @a = 1, @b = @c output;", "exec p @a = 1, @b = @c OUTPUT;")]
        [InlineData("create procedure p @a int output,", "create procedure p @a int OUTPUT,")]
        [InlineData("when not matched ", "when not MATCHED ")]
        [InlineData("create trigger tr on t after ", "create trigger tr on t AFTER ")]
        [InlineData("select a from t order by a offset 10 rows ", "select a from t order by a offset 10 ROWS ")]
        [InlineData("begin catch throw;", "begin catch THROW;")]
        public void NonReservedKeywordsInKeywordContexts(string typed, string expected)
        {
            Assert.Equal(expected, Type(typed));
        }

        [Theory]
        [InlineData("select date ")] // a column named date
        [InlineData("select a as type,")] // an alias
        [InlineData("select t.count(")]
        [InlineData("select partition ")]
        [InlineData("select x from rows ")]
        [InlineData("select a from t output ")]
        [InlineData("select a try ")]
        [InlineData("select a from dbo.Status ")]
        [InlineData("insert into Day (")] // a table named like a function
        [InlineData("declare @a dbo.MyType ")]
        [InlineData("select @select ")]
        [InlineData("select #from ")]
        [InlineData("select [select] ")]
        [InlineData("select \"from\" ")]
        [InlineData("select 'select ")]
        [InlineData("select 'a' as [x from ")]
        [InlineData("-- select ")]
        [InlineData("/* select from ")]
        [InlineData("/* /* nested */ select ")]
        [InlineData("select abc")]
        [InlineData("select a.")]
        [InlineData("goto Done\nDone:")]
        public void NamesStringsAndCommentsAreLeftAlone(string typed)
        {
            Assert.Equal(typed, Type(typed));
        }

        [Fact]
        public void CodeAfterClosedCommentsAndStringsIsCased()
        {
            Assert.Equal("select 'it''s' /* c */ -- x\nFROM ", Type("select 'it''s' /* c */ -- x\nfrom "));
            Assert.Equal("select [a]]b] FROM ", Type("select [a]]b] from "));
        }

        [Fact]
        public void NoFormatRegionsAreLeftAlone()
        {
            Assert.Equal("-- noformat\nselect ", Type("-- noformat\nselect "));
            Assert.Equal("-- noformat\nselect 1\n-- endnoformat\nSELECT ", Type("-- noformat\nselect 1\n-- endnoformat\nselect "));
        }

        [Fact]
        public void OnlyOneLineBreakBetweenWordAndCaret()
        {
            Assert.Equal("select\n\n", Type("select\n\n"));
            Assert.Equal("SELECT \n", Type("select \n"));
        }

        [Fact]
        public void EditIsAPureCaseChangeOfTheWord()
        {
            var text = "select a from t where ";
            var edit = Upper.CaseWordBeforeCaret(text, text.Length).Value;
            Assert.Equal(text.IndexOf("where", System.StringComparison.Ordinal), edit.Start);
            Assert.Equal(5, edit.Length);
            Assert.Equal("WHERE", edit.NewText);
        }

        [Fact]
        public void CaretInTheMiddleOfTheDocumentOnlyReadsWhatIsBeforeIt()
        {
            var text = "select a from t where b = 1";
            int caret = "select ".Length;
            var edit = Upper.CaseWordBeforeCaret(text, caret).Value;
            Assert.Equal("SELECT a from t where b = 1", edit.ApplyTo(text));
        }

        [Fact]
        public void AlreadyCasedOrDisabledGivesNoEdit()
        {
            Assert.Null(Upper.CaseWordBeforeCaret("SELECT ", 7));
            var off = Engine(CaseStyle.Upper, CaseStyle.Upper, CaseStyle.Upper, enabled: false);
            Assert.Null(off.CaseWordBeforeCaret("select ", 7));
            Assert.False(off.MayRecaseWord("select"));
            Assert.Null(Upper.CaseWordBeforeCaret("select", 6)); // no delimiter typed
            Assert.Null(Upper.CaseWordBeforeCaret("", 0));
            Assert.Null(Upper.CaseWordBeforeCaret(null, 3));
        }

        [Fact]
        public void PreCheckIsCheap()
        {
            Assert.True(Upper.MayRecaseWord("select"));
            Assert.True(Upper.MayRecaseWord("nocount"));
            Assert.True(Upper.MayRecaseWord("varchar"));
            Assert.False(Upper.MayRecaseWord("SELECT"));
            Assert.False(Upper.MayRecaseWord("CustomerName"));
            Assert.False(Upper.MayRecaseWord("@select"));
            Assert.False(Upper.MayRecaseWord(""));
            Assert.False(new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas()).MayRecaseWord("select"));
        }

        [Fact]
        public void LowerCaseProfileLowersKeywords()
        {
            var e = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
            Assert.Equal("select a from t where ", ApplyAll("SELECT a from t WHERE ", e));
        }

        /// <summary>Simulates typing the text character by character.</summary>
        private static string ApplyAll(string text, QuillEngine e)
        {
            var typed = "";
            foreach (var c in text)
            {
                typed += c;
                var edit = e.CaseWordBeforeCaret(typed, typed.Length);
                if (edit.HasValue) typed = edit.Value.ApplyTo(typed);
            }
            return typed;
        }

        [Fact]
        public void TypingAWholeScriptCharacterByCharacter()
        {
            const string sql = "create procedure dbo.p @id int, @name varchar(50) output as\nbegin\nset nocount on;\n" +
                "select count(*), max(t.date), cast(t.status as int) from dbo.Orders as t with (nolock) where t.type = 'select from' and t.id = @id;\n" +
                "end\n";
            const string expected = "CREATE PROCEDURE dbo.p @id INT, @name VARCHAR(50) OUTPUT AS\nBEGIN\nSET NOCOUNT ON;\n" +
                "SELECT COUNT(*), MAX(t.date), CAST(t.status AS INT) FROM dbo.Orders AS t WITH (NOLOCK) WHERE t.type = 'select from' AND t.id = @id;\n" +
                "END\n";
            Assert.Equal(expected, ApplyAll(sql, Upper));
        }
    }
}

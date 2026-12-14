using Quill.Core.Vim;
using Xunit;

namespace Quill.Core.Tests
{
    public class SurroundTests
    {
        /// <summary>
        /// Runs one command on text with the caret at '|' and returns the result with the caret at '|', or null
        /// when the plan does nothing.
        /// </summary>
        private static string Do(string withCaret, string start, string keys, int selStart = 0, int selEnd = 0, bool linewise = false)
        {
            int caret = withCaret.IndexOf('|');
            string text = withCaret.Remove(caret, 1);
            var k = start == "ys" ? SurroundKeys.Add() : start == "ds" ? SurroundKeys.Delete() : start == "cs" ? SurroundKeys.Change() : SurroundKeys.Visual(linewise);
            var step = SurroundStep.More;
            foreach (char c in keys)
            {
                step = k.Feed(c);
                if (step != SurroundStep.More) break;
            }
            Assert.Equal(SurroundStep.Ready, step);
            var plan = Surround.Plan(text, caret, k, selStart, selEnd, "\t");
            if (plan == null) return null;
            return plan.Apply(text).Insert(plan.Caret, "|");
        }

        [Theory]
        [InlineData("select |name from t", "iw\"", "select |\"name\" from t")]
        [InlineData("select cou|nt from t", "iw(", "select |( count ) from t")]
        [InlineData("select cou|nt from t", "iw)", "select |(count) from t")]
        [InlineData("select cou|nt from t", "iwb", "select |(count) from t")]
        [InlineData("select cou|nt from t", "iw]", "select |[count] from t")]
        [InlineData("select cou|nt from t", "iw[", "select |[ count ] from t")]
        [InlineData("select cou|nt from t", "iw}", "select |{count} from t")]
        [InlineData("select cou|nt from t", "iw<", "select |< count > from t")]
        [InlineData("select cou|nt from t", "iw>", "select |<count> from t")]
        [InlineData("select cou|nt from t", "iw*", "select |*count* from t")]
        [InlineData("x = dbo.|Table1 y", "iW]", "x = |[dbo.Table1] y")]
        [InlineData("select |name, id", "w\"", "select |\"name\", id")]
        [InlineData("select |name id", "w'", "select |'name' id")]
        [InlineData("select |name id", "e'", "select |'name' id")]
        [InlineData("select |a, b  ", "$)", "select |(a, b)  ")]
        [InlineData("select #|moo", "iw]", "select #|[moo]")]
        [InlineData("x = \"a|b\" y", "a\")", "x = |(\"ab\") y")]
        [InlineData("count(|a + b)", "i(\"", "count(|\"a + b\")")]
        [InlineData("count(|a + b) x", "a('", "count|'(a + b)' x")]
        public void Add(string text, string keys, string expected)
        {
            Assert.Equal(expected, Do(text, "ys", keys));
        }

        [Fact]
        public void AddLineTakesTheLineWithoutItsIndentOrTrailingBlanks()
        {
            Assert.Equal("    |(select 1 + 2)  ", Do("    select 1 |+ 2  ", "ys", "s)"));
            Assert.Equal("\tfrom t\r\n|'where x = 1'\r\n", Do("\tfrom t\r\nwhere |x = 1\r\n", "ys", "s'"));
        }

        [Theory]
        [InlineData("select \"my |col\" from t", "\"", "select my |col from t")]
        [InlineData("select ( a |+ b ) * 2", "(", "select a |+ b * 2")]
        [InlineData("select ( a |+ b ) * 2", ")", "select  a |+ b  * 2")]
        [InlineData("select (a + (b|c) + d)", "(", "select (a + b|c + d)")]
        [InlineData("select (|a + (bc) + d)", "b", "select |a + (bc) + d")]
        [InlineData("select |(1)", "(", "select |1")]
        [InlineData("select (1|)", ")", "select 1|")]
        [InlineData("select [Order |Id] from t", "]", "select Order |Id from t")]
        [InlineData("where name = 'it''s |ok'", "'", "where name = it''s |ok")]
        [InlineData("where name = 'it'|'s ok'", "'", "where name = it'|'s ok")]
        [InlineData("where x in ('(', |y)", "(", "where x in '(', |y")]
        [InlineData("select 1 -- (not this\r\nfrom (|t)", "(", "select 1 -- (not this\r\nfrom |t")]
        [InlineData("select *a|b* from t", "*", "select a|b from t")]
        [InlineData("|select 'a' from t", "'", "|select a from t")] // the next pair on the line; the caret stays
        public void Delete(string text, string target, string expected)
        {
            Assert.Equal(expected, Do(text, "ds", target));
        }

        [Theory]
        [InlineData("select \"|a\" from t", "\"'", "select '|a' from t")]
        [InlineData("where x = 'a|bc'", "'(", "where x = ( a|bc )")]
        [InlineData("where x = 'a|bc'", "')", "where x = (a|bc)")]
        [InlineData("select (1 |+ 2)", ")]", "select [1 |+ 2]")]
        [InlineData("select ( 1 |+ 2 )", "(]", "select [1 |+ 2]")]
        [InlineData("select ( 1 |+ 2 )", ")]", "select [ 1 |+ 2 ]")]
        [InlineData("where name = 'it''s |ok'", "'\"", "where name = \"it''s |ok\"")]
        [InlineData("select [Order |Id]", "]\"", "select \"Order |Id\"")]
        public void Change(string text, string keys, string expected)
        {
            Assert.Equal(expected, Do(text, "cs", keys));
        }

        [Theory]
        [InlineData("select 1", "ds", "(")]
        [InlineData("select 1", "ds", "\"")]
        [InlineData("select (1", "ds", ")")]
        [InlineData("select 'open", "cs", "'\"")]
        [InlineData("select a |  ", "ys", "w\"")]
        public void NoPairNoEdit(string text, string start, string keys)
        {
            Assert.Null(Do(text.Contains("|") ? text : "|" + text, start, keys));
        }

        [Theory]
        [InlineData("ys", "q")]
        [InlineData("ys", "ix")]
        [InlineData("ys", "iw1")]
        [InlineData("ds", "x")]
        [InlineData("cs", "\"q")]
        public void KeysThatDoNotFitCancel(string start, string keys)
        {
            var k = start == "ys" ? SurroundKeys.Add() : start == "ds" ? SurroundKeys.Delete() : SurroundKeys.Change();
            var step = SurroundStep.More;
            foreach (char c in keys)
            {
                step = k.Feed(c);
                if (step != SurroundStep.More) break;
            }
            Assert.Equal(SurroundStep.Cancel, step);
        }

        [Fact]
        public void TypedKeysAreShown()
        {
            var k = SurroundKeys.Add();
            k.Feed('i');
            k.Feed('w');
            Assert.Equal("ysiw", k.Typed);
        }

        [Fact]
        public void VisualCharacterwise()
        {
            // "select abc": abc is 7..10.
            Assert.Equal("select |'abc'", Do("|select abc", "S", "'", 7, 10));
            Assert.Equal("select |( abc )", Do("|select abc", "S", "(", 7, 10));
        }

        [Fact]
        public void VisualLinewisePutsTheCharactersOnLinesOfTheirOwn()
        {
            const string text = "|select 1\r\nfrom t\r\nwhere x = 1";
            // The first two lines, with the last line break (as a linewise selection has it).
            string result = Do(text, "S", "(", 0, "select 1\r\nfrom t\r\n".Length, linewise: true);
            Assert.Equal("|(\r\n\tselect 1\r\n\tfrom t\r\n)\r\nwhere x = 1", result);
        }

        [Fact]
        public void VisualLinewiseKeepsTheIndent()
        {
            const string text = "|begin\n    select 1\n    select 2\nend";
            int s = "begin\n".Length, e = "begin\n    select 1\n    select 2\n".Length;
            string result = Do(text, "S", "{", s, e, linewise: true);
            Assert.Equal("begin\n    |{\n\t    select 1\n\t    select 2\n    }\nend", result);
        }
    }
}

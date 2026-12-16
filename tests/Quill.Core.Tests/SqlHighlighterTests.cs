using System.Linq;
using Quill.Core.Analysis;
using Xunit;

namespace Quill.Core.Tests
{
    public class SqlHighlighterTests
    {
        private static SqlTokenKind? KindAt(string sql, string piece, int occurrence = 0)
        {
            int at = -1;
            for (int i = 0; i <= occurrence; i++) at = sql.IndexOf(piece, at + 1, System.StringComparison.Ordinal);
            var span = SqlHighlighter.Spans(sql).Where(s => s.Start <= at && at < s.End).Cast<SqlSpan?>().FirstOrDefault();
            return span?.Kind;
        }

        [Fact]
        public void ColorsLikeTheSsmsEditor()
        {
            const string sql = "select count(*), left(p.Name, 3), @@rowcount -- note\nfrom dbo.Plant as p left join dbo.Bed b on b.Id = p.BedId\nwhere p.Zone is not null and p.Name like N'fern%' and p.Qty > 10 and @x = 1";
            Assert.Equal(SqlTokenKind.Keyword, KindAt(sql, "select"));
            Assert.Equal(SqlTokenKind.Function, KindAt(sql, "count"));
            Assert.Equal(SqlTokenKind.Function, KindAt(sql, "left"));       // left( is the function
            Assert.Equal(SqlTokenKind.Operator, KindAt(sql, "left", 1));    // left join is an operator
            Assert.Equal(SqlTokenKind.Operator, KindAt(sql, "join"));
            Assert.Equal(SqlTokenKind.Operator, KindAt(sql, "null"));
            Assert.Equal(SqlTokenKind.Function, KindAt(sql, "@@rowcount"));
            Assert.Equal(SqlTokenKind.Comment, KindAt(sql, "-- note"));
            Assert.Equal(SqlTokenKind.String, KindAt(sql, "N'fern%'"));
            Assert.Equal(SqlTokenKind.Number, KindAt(sql, "10"));
            Assert.Equal(SqlTokenKind.Variable, KindAt(sql, "@x"));
            Assert.Equal(SqlTokenKind.Punctuation, KindAt(sql, ","));
            Assert.Null(KindAt(sql, "Plant"));                               // names stay plain
        }

        [Fact]
        public void ANameAfterADotIsNotAFunction()
        {
            Assert.Null(KindAt("select t.Left from t", "Left"));
        }

        [Fact]
        public void UnfinishedSqlStillColors()
        {
            Assert.Equal(SqlTokenKind.Keyword, KindAt("select 'unterminated", "select"));
            Assert.Empty(SqlHighlighter.Spans(""));
        }
    }
}

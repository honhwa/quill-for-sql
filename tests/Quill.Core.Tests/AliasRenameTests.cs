using System.Collections.Generic;
using System.Linq;
using System.Text;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Renaming a table alias: which references follow it, and which names are refused.</summary>
    public class AliasRenameTests
    {
        private static readonly QuillEngine Engine = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());

        private static (string text, int caret) Split(string textWithCaret)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.True(caret >= 0, "no caret marker");
            return (textWithCaret.Remove(caret, 1), caret);
        }

        private static string Apply(string text, IEnumerable<ExpansionEdit> edits)
        {
            var sb = new StringBuilder();
            int at = 0;
            foreach (var e in edits.OrderBy(e => e.Start))
            {
                sb.Append(text, at, e.Start - at).Append(e.NewText);
                at = e.Start + e.Length;
            }
            return sb.Append(text, at, text.Length - at).ToString();
        }

        /// <summary>The text with the alias at the caret renamed (declaration and references).</summary>
        private static string Renamed(string textWithCaret, string newName)
        {
            var (text, caret) = Split(textWithCaret);
            var alias = Engine.AliasAt(text, caret);
            Assert.NotNull(alias);
            var result = alias.RenameTo(newName);
            Assert.True(result.Success, result.Error);
            return Apply(text, result.Edits);
        }

        private static AliasRenameResult Refused(string textWithCaret, string newName)
        {
            var (text, caret) = Split(textWithCaret);
            var alias = Engine.AliasAt(text, caret);
            Assert.NotNull(alias);
            var result = alias.RenameTo(newName);
            Assert.False(result.Success);
            Assert.True(result.ReferenceEdits.Count == 0 && result.DeclarationEdit == null);
            return result;
        }

        // ---------------------------------------------------------------- what follows the alias

        [Fact]
        public void Select_EveryClause()
        {
            Assert.Equal(
                "select cust.Region, count(*) from Customer as cust join Invoice i on i.CustomerId = cust.Id where cust.Score > 0 group by cust.Region having max(cust.Score) > 1 order by cust.Region",
                Renamed("select c.Region, count(*) from Customer as c| join Invoice i on i.CustomerId = c.Id where c.Score > 0 group by c.Region having max(c.Score) > 1 order by c.Region", "cust"));
        }

        [Fact]
        public void TableHintsWindowsAndInSubqueries()
        {
            Assert.Equal(
                "select row_number() over (partition by cu.Region order by cu.Score desc) as n from Customer cu with (nolock) where cu.Id in (select i.CustomerId from Invoice i where i.Amount > cu.Score)",
                Renamed("select row_number() over (partition by c.Region order by c.Score desc) as n from Customer c| with (nolock) where c.Id in (select i.CustomerId from Invoice i where i.Amount > c.Score)", "cu"));
        }

        [Fact]
        public void UnfinishedReference_StillFollows()
        {
            Assert.Equal("select cu. from Customer cu", Renamed("select c. from Customer c|", "cu"));
        }

        [Fact]
        public void StarAndCase_AreReferencesToo()
        {
            Assert.Equal("select cu.*, cu.Name from Customer cu", Renamed("select c.*, C.Name from Customer c|", "cu"));
        }

        [Fact]
        public void FromAReference_RenamesTheDeclarationToo()
        {
            Assert.Equal("select cu.Name from Customer cu where cu.Id = 1", Renamed("select c|.Name from Customer c where c.Id = 1", "cu"));
            Assert.Equal("select cu.Name from Customer cu where cu.Id = 1", Renamed("select c.Name from Customer c where |c.Id = 1", "cu"));
        }

        [Fact]
        public void CaretAtEitherEndOfTheDeclaration()
        {
            Assert.Equal("select cu.Name from Customer cu", Renamed("select c.Name from Customer c|", "cu"));
            Assert.Equal("select cu.Name from Customer cu", Renamed("select c.Name from Customer |c", "cu"));
        }

        [Fact]
        public void SubqueryWithItsOwnAlias_IsLeftAlone()
        {
            Assert.Equal(
                "select cu.Name from Customer cu where exists (select 1 from Contact c where c.Kind = 1) and cu.Id > 0",
                Renamed("select c.Name from Customer c| where exists (select 1 from Contact c where c.Kind = 1) and c.Id > 0", "cu"));
            // And the inner one renames only inside.
            Assert.Equal(
                "select c.Name from Customer c where exists (select 1 from Contact k where k.Kind = 1) and c.Id > 0",
                Renamed("select c.Name from Customer c where exists (select 1 from Contact c| where c.Kind = 1) and c.Id > 0", "k"));
        }

        [Fact]
        public void CorrelatedSubquery_Follows()
        {
            Assert.Equal(
                "select cu.Name from Customer cu where exists (select 1 from Invoice i where i.CustomerId = cu.Id)",
                Renamed("select c.Name from Customer c| where exists (select 1 from Invoice i where i.CustomerId = c.Id)", "cu"));
        }

        [Fact]
        public void Apply_BodyFollows()
        {
            Assert.Equal(
                "select cu.Name, x.Total from Customer cu cross apply (select sum(i.Amount) as Total from Invoice i where i.CustomerId = cu.Id) x outer apply dbo.Scores(cu.Id) s",
                Renamed("select c.Name, x.Total from Customer c| cross apply (select sum(i.Amount) as Total from Invoice i where i.CustomerId = c.Id) x outer apply dbo.Scores(c.Id) s", "cu"));
        }

        [Fact]
        public void Cte_BodyAndOuterQueryAreSeparate()
        {
            const string sql = "with recent as (select c.Id from Customer c where c.Score > 1) select c.Id from recent c where c.Id > 5";
            Assert.Equal("with recent as (select cu.Id from Customer cu where cu.Score > 1) select c.Id from recent c where c.Id > 5",
                Renamed(sql.Replace("Customer c ", "Customer c| "), "cu"));
            Assert.Equal("with recent as (select c.Id from Customer c where c.Score > 1) select r.Id from recent r where r.Id > 5",
                Renamed(sql.Replace("recent c ", "recent c| "), "r"));
        }

        [Fact]
        public void DerivedTable_AliasAndInside()
        {
            const string sql = "select d.n from (select count(*) as n, c.Region from Customer c group by c.Region) d where d.n > 1";
            Assert.Equal("select totals.n from (select count(*) as n, c.Region from Customer c group by c.Region) totals where totals.n > 1",
                Renamed(sql.Replace(") d", ") d|"), "totals"));
            Assert.Equal("select d.n from (select count(*) as n, cu.Region from Customer cu group by cu.Region) d where d.n > 1",
                Renamed(sql.Replace("Customer c ", "Customer c| "), "cu"));
        }

        [Fact]
        public void Union_MembersAreSeparate()
        {
            const string sql = "select c.Name from Customer c where c.Id > 1 union all select c.Name from Contact c where c.Kind = 2";
            Assert.Equal("select cu.Name from Customer cu where cu.Id > 1 union all select c.Name from Contact c where c.Kind = 2",
                Renamed(sql.Replace("Customer c ", "Customer c| "), "cu"));
            Assert.Equal("select c.Name from Customer c where c.Id > 1 union all select k.Name from Contact k where k.Kind = 2",
                Renamed(sql.Replace("Contact c ", "Contact c| "), "k"));
        }

        [Fact]
        public void Update_TargetAndFrom()
        {
            Assert.Equal("update cu set cu.Score = 0 output inserted.Id, cu.Name from Customer cu where cu.Id = 1",
                Renamed("update c set c.Score = 0 output inserted.Id, c.Name from Customer c| where c.Id = 1", "cu"));
            // From the target itself.
            Assert.Equal("update cu set cu.Score = 0 from Customer cu where cu.Id = 1",
                Renamed("update c| set c.Score = 0 from Customer c where c.Id = 1", "cu"));
        }

        [Fact]
        public void Delete_TargetAndFrom()
        {
            Assert.Equal("delete cu from Customer cu join Invoice i on i.CustomerId = cu.Id where i.Amount = 0",
                Renamed("delete c from Customer c| join Invoice i on i.CustomerId = c.Id where i.Amount = 0", "cu"));
        }

        [Fact]
        public void Merge_TargetAndSource()
        {
            const string sql = "merge Customer as t using (select Id, Score from Staging) as s on t.Id = s.Id " +
                "when matched then update set t.Score = s.Score when not matched then insert (Id, Score) values (s.Id, s.Score) output inserted.Id, s.Id;";
            Assert.Equal(sql.Replace("as s ", "as src ").Replace("s.", "src.").Replace("inserted.", "inserted."),
                Renamed(sql.Replace("as s ", "as s| "), "src"));
            Assert.Equal(sql.Replace("as t ", "as tgt ").Replace("t.Id", "tgt.Id").Replace("t.Score", "tgt.Score"),
                Renamed(sql.Replace("as t ", "as t| "), "tgt"));
        }

        [Fact]
        public void OnlyTheStatement()
        {
            Assert.Equal("select cu.Id from Customer cu; select c.Id from Contact c\nGO\nselect c.Id from Customer c",
                Renamed("select c.Id from Customer c|; select c.Id from Contact c\nGO\nselect c.Id from Customer c", "cu"));
            Assert.Equal("select c.Id from Customer c; select k.Id from Contact k\nGO\nselect c.Id from Customer c",
                Renamed("select c.Id from Customer c; select c.Id from Contact c|\nGO\nselect c.Id from Customer c", "k"));
        }

        [Fact]
        public void Brackets()
        {
            // Bracketed references keep their brackets.
            Assert.Equal("select [cu].Name, cu.Id from Customer as cu", Renamed("select [c].Name, c.Id from Customer as [c]|", "cu"));
            // A bracketed new name is bracketed everywhere: a reserved word is fine that way.
            Assert.Equal("select [order].Name, [order].Id from Customer as [order]", Renamed("select [c].Name, c.Id from Customer as c|", "[order]"));
            Assert.Equal("select [a]]b].Name from Customer [a]]b]", Renamed("select c.Name from Customer c|", "[a]]b]"));
        }

        [Fact]
        public void SiblingScopeWithTheNewName_IsFine()
        {
            // The subquery's i is not visible where c is used, and c is not used inside it.
            Assert.Equal("select (select max(i.Amount) from Invoice i) as m, i.Name from Customer i",
                Renamed("select (select max(i.Amount) from Invoice i) as m, c.Name from Customer c|", "i"));
        }

        [Fact]
        public void ResultCountsAndOffsets()
        {
            var (text, caret) = Split("select c.Name, [c].Id from Customer c| where c.Id = 1");
            var alias = Engine.AliasAt(text, caret);
            Assert.Equal("c", alias.OldName);
            Assert.Equal(text.IndexOf("Customer c") + 9, alias.Declaration.Start);
            Assert.Equal(3, alias.References.Count);
            var r = alias.RenameTo("cu");
            Assert.Equal("cu", r.NewName);
            Assert.Equal(new[] { "cu", "[cu]", "cu" }, r.ReferenceEdits.Select(e => e.NewText));
            Assert.Equal("cu", r.DeclarationEdit.NewText);
        }

        // ---------------------------------------------------------------- refused

        [Fact]
        public void Clash_SameScope()
        {
            const string sql = "select c.Name, i.Amount from Customer c| join Invoice i on i.CustomerId = c.Id";
            Assert.True(Refused(sql, "i").Taken);
            Assert.True(Refused(sql, "I").Taken);
            Assert.True(Refused(sql, "[i]").Taken);
        }

        [Fact]
        public void Clash_UnaliasedTableName()
        {
            Assert.True(Refused("select Invoice.Amount, c.Name from Customer c| join Invoice on Invoice.CustomerId = c.Id", "Invoice").Taken);
        }

        [Fact]
        public void Clash_WouldCaptureAnOuterReference()
        {
            // Renaming the inner i to c would make c.Id mean the invoice.
            Assert.True(Refused("select c.Name from Customer c where exists (select 1 from Invoice i| where i.CustomerId = c.Id)", "c").Taken);
        }

        [Fact]
        public void Clash_InnerScopeDeclaresTheNewName()
        {
            // c.Id inside the subquery would become x.Id, which means the subquery's own x.
            Assert.True(Refused("select c.Name from Customer c| where exists (select 1 from Invoice x where x.CustomerId = c.Id)", "x").Taken);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("on")]
        [InlineData("select")]
        [InlineData("1x")]
        [InlineData("a b")]
        [InlineData("@x")]
        [InlineData("#x")]
        [InlineData("[open")]
        [InlineData("[a]b]")]
        [InlineData("[]")]
        public void Invalid_Names(string name)
        {
            var r = Refused("select c.Name from Customer c|", name);
            Assert.False(r.Taken);
            Assert.False(string.IsNullOrEmpty(r.Error));
        }

        [Fact]
        public void ReservedWordMessage_SuggestsBrackets()
        {
            Assert.Contains("[on]", Refused("select c.Name from Customer c|", "on").Error);
        }

        // ---------------------------------------------------------------- not an alias

        [Theory]
        [InlineData("select c.Name from Custo|mer c")]
        [InlineData("select c.Na|me from Customer c")]
        [InlineData("select Name from Customer| ")]
        [InlineData("select x.Name| from Customer c")]
        [InlineData("-- from Customer c|\nselect 1")]
        public void NotAnAlias(string sql)
        {
            var (text, caret) = Split(sql);
            Assert.Null(Engine.AliasAt(text, caret));
        }

        [Fact]
        public void DeclarationOnly_IgnoresReferences()
        {
            var (text, caret) = Split("select c|.Name from Customer c");
            Assert.NotNull(Engine.AliasAt(text, caret));
            Assert.Null(Engine.AliasDeclarationAt(text, caret));
            var (text2, caret2) = Split("select c.Name from Customer c|");
            Assert.NotNull(Engine.AliasDeclarationAt(text2, caret2));
        }

        [Fact]
        public void NoReferences_IsStillAnAlias()
        {
            var (text, caret) = Split("select 1 from Customer c|");
            var a = Engine.AliasDeclarationAt(text, caret);
            Assert.NotNull(a);
            Assert.Empty(a.References);
        }
    }
}

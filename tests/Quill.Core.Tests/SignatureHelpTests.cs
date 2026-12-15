using System.Linq;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    public class SignatureHelpTests
    {
        private static readonly QuillEngine Engine = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());

        internal static StaticMetadata Shop()
        {
            DbColumn Col(string name, string type) => new DbColumn { Name = name, DataType = type };
            var db = new DatabaseModel
            {
                Name = "Shop",
                Objects =
                {
                    new DbObject { Schema = "Sales", Name = "Customer", Kind = DbObjectKind.Table, Columns = { Col("CustomerID", "int"), Col("PersonID", "int"), Col("TerritoryID", "int") } },
                    new DbObject
                    {
                        Schema = "Sales", Name = "SalesOrderHeader", Kind = DbObjectKind.Table,
                        Columns = { Col("SalesOrderID", "int"), Col("CustomerID", "int"), Col("TotalDue", "money"), Col("Status", "tinyint") },
                    },
                    new DbObject { Schema = "Production", Name = "Product", Kind = DbObjectKind.Table, Columns = { Col("ProductID", "int"), Col("Name", "nvarchar(50)") } },
                    new DbObject
                    {
                        Schema = "dbo", Name = "uspGetCustomer", Kind = DbObjectKind.Procedure,
                        Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" }, new DbParameter { Name = "@Verbose", DataType = "bit", HasDefault = true } },
                    },
                    new DbObject
                    {
                        Schema = "dbo", Name = "uspCount", Kind = DbObjectKind.Procedure,
                        Parameters = { new DbParameter { Name = "@Total", DataType = "int", IsOutput = true } },
                    },
                    new DbObject
                    {
                        Schema = "dbo", Name = "ufnGetTotal", Kind = DbObjectKind.ScalarFunction, ReturnType = "money",
                        Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" }, new DbParameter { Name = "@From", DataType = "date" } },
                    },
                    new DbObject
                    {
                        Schema = "dbo", Name = "tvfOrders", Kind = DbObjectKind.TableFunction,
                        Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" } },
                        Columns = { Col("SalesOrderID", "int"), Col("TotalDue", "money") },
                    },
                },
            };
            return new StaticMetadata(db);
        }

        private static readonly StaticMetadata Md = Shop();

        /// <summary>Signature help at the '|' in the text.</summary>
        private static SignatureHelpResult At(string textWithCaret, ICompletionMetadata md = null)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.True(caret >= 0, "no caret marker");
            return Engine.SignatureAt(textWithCaret.Remove(caret, 1), caret, md ?? Md);
        }

        private static void AssertActive(string textWithCaret, string function, int active)
        {
            var r = At(textWithCaret);
            Assert.NotNull(r);
            Assert.Equal(function, r.Signature.Name);
            Assert.Equal(active, r.ActiveParameter);
        }

        // ---------------------------------------------------------------- built-in functions

        [Fact]
        public void Builtin_ActiveParameterFollowsCommas()
        {
            AssertActive("select dateadd(|", "DATEADD", 0);
            AssertActive("select dateadd(day, |", "DATEADD", 1);
            AssertActive("select dateadd(day, 1, |) from t", "DATEADD", 2);
            AssertActive("select DateAdd(day, 1|, x)", "DATEADD", 1);
        }

        [Fact]
        public void Builtin_LabelHasParameterLoci()
        {
            var r = At("select datediff(|");
            Assert.Equal("DATEDIFF(datepart, startdate, enddate) returns int", r.Signature.Label);
            foreach (var p in r.Signature.Parameters)
                Assert.Equal(p.Label, r.Signature.Label.Substring(p.LabelStart, p.Label.Length));
            Assert.Equal("startdate", r.Signature.Parameters[1].Label);
            Assert.Contains("quarter", r.Signature.Parameters[0].Documentation);
        }

        [Fact]
        public void Builtin_OptionalAndRepeatingParameters()
        {
            var r = At("select charindex('a', s, |");
            Assert.Equal("[start_location]", r.Active.Label);
            AssertActive("select coalesce(a, b, c, d, |", "COALESCE", 2);
            AssertActive("select concat(a, b, c, d|", "CONCAT", 2);
            // Too many arguments: nothing to highlight.
            AssertActive("select isnull(a, b, |", "ISNULL", -1);
        }

        [Fact]
        public void Builtin_CastUsesAsInsteadOfComma()
        {
            var r = At("select cast(x |");
            Assert.Equal("CAST(expression AS data_type)", r.Signature.Label);
            Assert.Equal(0, r.ActiveParameter);
            AssertActive("select cast(x as |", "CAST", 1);
            AssertActive("select try_cast(x as decimal(18, |", "TRY_CAST", 1);
            AssertActive("select cast(x as char(|", "CAST", 1);
        }

        [Fact]
        public void Builtin_ConvertTypeLengthIsNotACall()
        {
            AssertActive("select convert(varchar(|", "CONVERT", 0);
            AssertActive("select convert(char(10), x, |", "CONVERT", 2);
            AssertActive("select char(|", "CHAR", 0);
        }

        [Fact]
        public void Builtin_Trim()
        {
            AssertActive("select trim(|", "TRIM", 1);
            AssertActive("select trim(| from s)", "TRIM", 0);
            AssertActive("select trim('x' from |", "TRIM", 1);
        }

        [Fact]
        public void Builtin_NoArguments()
        {
            var r = At("select row_number(|");
            Assert.Equal("ROW_NUMBER() OVER ([PARTITION BY ...] ORDER BY ...) returns bigint", r.Signature.Label);
            Assert.Equal(-1, r.ActiveParameter);
            Assert.Null(At("select getdate()|"));
            Assert.Null(At("select count(*) over (partition by |"));
        }

        [Fact]
        public void Nested_InnermostCallWins_GroupingParenthesesAreSkipped()
        {
            AssertActive("select isnull(dateadd(day, |", "DATEADD", 1);
            AssertActive("select isnull(dateadd(day, 1, x), |", "ISNULL", 1);
            AssertActive("select iif(x in (1, 2|), 1, 0)", "IIF", 0);
            AssertActive("select round((a + b) * (c|", "ROUND", 0);
        }

        [Fact]
        public void Subquery_StopsTheSearch()
        {
            Assert.Null(At("select coalesce((select max(x) from t where |), 0)"));
            Assert.Null(At("select * from t where x in (select y from u where |)"));
        }

        [Fact]
        public void StringArgumentCounts_CommentDoesNot()
        {
            AssertActive("select datename(month, '2024|", "DATENAME", 1);
            AssertActive("select replace(s, 'a, b|', 'c')", "REPLACE", 1);
            Assert.Null(At("select dateadd(day, -- days|\n 1, x)"));
        }

        [Fact]
        public void ApplicableSpan_CoversNameToClosingParen()
        {
            string text = "select x, dateadd(day, 1, y) from t";
            int caret = text.IndexOf("1,");
            var r = Engine.SignatureAt(text, caret, Md);
            Assert.Equal("dateadd(day, 1, y)", text.Substring(r.ApplicableStart, r.ApplicableLength));
            Assert.Equal(text.IndexOf('('), r.OpenParen);
        }

        // ---------------------------------------------------------------- user functions

        [Fact]
        public void UserFunctions_FromMetadata()
        {
            var r = At("select dbo.ufnGetTotal(1, |");
            Assert.Equal(SignatureKind.Function, r.Signature.Kind);
            Assert.Equal("dbo.ufnGetTotal(@CustomerID int, @From date) returns money", r.Signature.Label);
            Assert.Equal(1, r.ActiveParameter);

            r = At("select * from dbo.tvfOrders(|) o");
            Assert.Equal("dbo.tvfOrders(@CustomerID int) returns table", r.Signature.Label);
            Assert.Equal(0, r.ActiveParameter);
        }

        [Fact]
        public void UserFunctions_QuotedAndThreePartNames()
        {
            AssertActive("select [dbo].[ufnGetTotal](1, |", "dbo.ufnGetTotal", 1);
            AssertActive("select Shop.dbo.ufnGetTotal(|", "dbo.ufnGetTotal", 0);
        }

        [Fact]
        public void UnknownNamesAndColumnLists_AreNotCalls()
        {
            Assert.Null(At("select dbo.nope(|"));
            Assert.Null(At("insert into Sales.Customer (|"));
            Assert.Null(At("create function dbo.ufnGetTotal(|"));
            Assert.Null(At("select dbo.ufnGetTotal(1, 2)|", null));
        }

        [Fact]
        public void NoMetadata_BuiltinsStillWork()
        {
            var r = Engine.SignatureAt("select left(name, ", 18, null);
            Assert.Equal("LEFT", r.Signature.Name);
            Assert.Equal(1, r.ActiveParameter);
            Assert.Null(Engine.SignatureAt("exec dbo.uspGetCustomer ", 24, null));
        }

        // ---------------------------------------------------------------- EXEC

        [Fact]
        public void Exec_PositionalArguments()
        {
            var r = At("exec dbo.uspGetCustomer |");
            Assert.Equal(SignatureKind.Procedure, r.Signature.Kind);
            Assert.Equal("dbo.uspGetCustomer @CustomerID int, [@Verbose bit]", r.Signature.Label);
            Assert.Equal(0, r.ActiveParameter);
            Assert.Equal(-1, r.OpenParen);
            AssertActive("exec dbo.uspGetCustomer 1, |", "dbo.uspGetCustomer", 1);
            AssertActive("EXECUTE uspGetCustomer 1, 0, |", "dbo.uspGetCustomer", -1);
            AssertActive("declare @rc int; exec @rc = dbo.uspGetCustomer 1|", "dbo.uspGetCustomer", 0);
        }

        [Fact]
        public void Exec_WhileTypingTheNameIsNotParameterInfo()
        {
            Assert.Null(At("exec dbo.uspGetCustomer|"));
            Assert.Null(At("exec dbo.|"));
            Assert.Null(At("exec dbo.uspGetCustomer 1; |"));
            Assert.Null(At("execute as user = 'x'|"));
        }

        [Fact]
        public void Exec_NamedArguments()
        {
            var r = At("exec dbo.uspGetCustomer @Verbose = |");
            Assert.Equal(1, r.ActiveParameter);
            Assert.Equal("@Verbose", r.NamedArgument);
            // After a named argument, the next one is the first parameter not given yet.
            AssertActive("exec dbo.uspGetCustomer @Verbose = 1, |", "dbo.uspGetCustomer", 0);
            // Typing a parameter name.
            AssertActive("exec dbo.uspGetCustomer @Ver|", "dbo.uspGetCustomer", 1);
            AssertActive("exec dbo.uspGetCustomer @CustomerID = 1, @Nope = |", "dbo.uspGetCustomer", -1);
        }

        [Fact]
        public void Exec_OutputParameterAndInsertExec()
        {
            var r = At("declare @n int; exec dbo.uspCount @n output|");
            Assert.Equal("dbo.uspCount @Total int output", r.Signature.Label);
            AssertActive("insert into #t exec dbo.uspGetCustomer 5, |", "dbo.uspGetCustomer", 1);
        }

        [Fact]
        public void Exec_NewLineAfterAFinishedArgumentEndsTheCall()
        {
            Assert.Null(At("exec dbo.uspGetCustomer 1\n|"));
            AssertActive("exec dbo.uspGetCustomer 1,\n    |", "dbo.uspGetCustomer", 1);
            AssertActive("exec dbo.uspGetCustomer\n    |", "dbo.uspGetCustomer", 0);
        }

        [Fact]
        public void Exec_SystemProcedures()
        {
            var r = At("exec sp_executesql N'select @a', N'@a int', |");
            Assert.Equal(SignatureKind.SystemProcedure, r.Signature.Kind);
            Assert.Equal(2, r.ActiveParameter);
            Assert.True(r.Active.IsVariadic);
            AssertActive("exec sp_executesql N'select @a', N'@a int', @a = 1, |", "sp_executesql", 2);
            AssertActive("exec sp_rename 'dbo.t.c', |", "sp_rename", 1);
            AssertActive("exec sys.sp_help |", "sp_help", 0);
        }

        [Fact]
        public void Exec_CallInsideAnArgumentWins()
        {
            AssertActive("exec dbo.uspGetCustomer @CustomerID = dbo.ufnGetTotal(|", "dbo.ufnGetTotal", 0);
            AssertActive("exec dbo.uspGetCustomer @CustomerID = (1 + 2), |", "dbo.uspGetCustomer", 1);
        }

        [Fact]
        public void Engine_NeverThrows()
        {
            Assert.Null(Engine.SignatureAt(null, 5, null));
            Assert.Null(Engine.SignatureAt("", 0, Md));
            Assert.Null(Engine.SignatureAt("select (((", 100, Md));
        }

        [Fact]
        public void BuiltinTable_LociMatchLabels()
        {
            foreach (var name in BuiltinSignatures.FunctionNames)
            {
                var s = BuiltinSignatures.Function(name);
                foreach (var p in s.Parameters)
                    Assert.Equal(p.Label, s.Label.Substring(p.LabelStart, p.Label.Length));
            }
        }
    }
}

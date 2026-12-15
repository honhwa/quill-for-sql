using System;
using System.Linq;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Core logic behind the execution monitor: open transaction reminder, warning text, message parsing.</summary>
    public class ExecutionMonitorTests
    {
        private static readonly QuillEngine Engine = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());

        private static int Open(string sql) => Engine.FindOpenTransactions(sql).Count;

        // ---------------------------------------------------------------- open transactions

        [Theory]
        [InlineData("begin tran;\nupdate dbo.Account set Status = 'Closed' where AccountId = 42;")]
        [InlineData("BEGIN TRANSACTION\nUPDATE dbo.Account SET Status = 1 WHERE AccountId = 1")]
        [InlineData("begin distributed transaction;\ndelete from dbo.Account where AccountId = 1;")]
        [InlineData("begin tran Cleanup with mark 'cleanup';\ndelete from dbo.Account where AccountId = 1;")]
        public void BeginWithoutCommitIsOpen(string sql)
        {
            Assert.Equal(1, Open(sql));
        }

        [Theory]
        [InlineData("begin tran;\nupdate dbo.Account set Status = 1 where AccountId = 1;\ncommit;")]
        [InlineData("begin tran;\nupdate dbo.Account set Status = 1 where AccountId = 1;\nrollback;")]
        [InlineData("begin transaction t1;\nupdate dbo.Account set Status = 1 where AccountId = 1;\ncommit transaction t1;")]
        [InlineData("begin tran;\nupdate dbo.Account set Status = 1 where AccountId = 1;\ncommit work;")]
        [InlineData("begin tran;\nupdate dbo.Account set Status = 1 where AccountId = 1;\nrollback work;")]
        [InlineData("begin tran\ngo\nupdate dbo.Account set Status = 1 where AccountId = 1\ngo\ncommit\ngo")]
        public void BalancedScriptIsClosed(string sql)
        {
            Assert.Equal(0, Open(sql));
        }

        [Fact]
        public void NestedTransactionsAreCounted()
        {
            Assert.Equal(2, Open("begin tran;\nbegin tran;\nbegin tran;\ncommit;"));
            Assert.Equal(0, Open("begin tran;\nbegin tran;\ncommit;\ncommit;"));
        }

        [Fact]
        public void RollbackClosesEveryLevel()
        {
            Assert.Equal(0, Open("begin tran;\nbegin tran;\nbegin tran;\nrollback;"));
            Assert.Equal(0, Open("begin tran Outer1;\nbegin tran;\nrollback tran Outer1;"));
            Assert.Equal(0, Open("declare @t sysname = 'x';\nbegin tran;\nrollback tran @t;"));
        }

        [Fact]
        public void RollbackToSavepointKeepsTheTransaction()
        {
            Assert.Equal(1, Open("begin tran;\nsave tran Step1;\ndelete from dbo.Account where AccountId = 1;\nrollback tran Step1;"));
            Assert.Equal(0, Open("begin tran;\nsave tran Step1;\nrollback tran Step1;\ncommit;"));
        }

        [Fact]
        public void ExtraCommitDoesNotGoNegative()
        {
            // The first COMMIT fails at run time (no transaction); it must not cancel out the later BEGIN.
            Assert.Equal(1, Open("commit;\nbegin tran;\nupdate dbo.Account set Status = 1 where AccountId = 1;"));
        }

        [Fact]
        public void ControlFlowClosesOnAnyPath()
        {
            // Both branches are read in order: no false reminder for the usual patterns.
            Assert.Equal(0, Open("begin tran;\nupdate dbo.Account set Status = 1 where AccountId = 1;\nif @@error = 0 commit; else rollback;"));
            Assert.Equal(0, Open(
                "begin try\n  begin tran;\n  update dbo.Account set Status = 1 where AccountId = 1;\n  commit;\nend try\n" +
                "begin catch\n  if @@trancount > 0 rollback;\n  throw;\nend catch"));
            Assert.Equal(0, Open("while 1 = 0\nbegin\n  begin tran;\n  delete from dbo.Account where AccountId = 1;\n  commit;\nend"));
        }

        [Fact]
        public void CommentsStringsAndBlocksAreIgnored()
        {
            Assert.Equal(0, Open("-- begin tran\n/* begin transaction */\nselect 'begin tran' as Note;"));
            Assert.Equal(0, Open("exec ('begin tran; update dbo.Account set Status = 1;');"));
            Assert.Equal(0, Open("begin\n  select 1;\nend"));
            Assert.Equal(0, Open("select 1 as Tran1;"));
        }

        [Fact]
        public void RoutineBodiesAreNotRun()
        {
            Assert.Equal(0, Open("create procedure dbo.uspStart as\nbegin tran;\nupdate dbo.Account set Status = 1;\ngo"));
            Assert.Equal(0, Open("create or alter trigger dbo.trAccount on dbo.Account after update as\nbegin\n  begin tran;\nend\ngo"));
        }

        [Fact]
        public void BatchThatDoesNotParseIsSkipped()
        {
            Assert.Equal(0, Open("begin tran;\nselect from where;\ngo"));
            Assert.Equal(1, Open("select from where;\ngo\nbegin tran;\ngo"));
        }

        [Fact]
        public void LineOfTheOutermostOpenTransaction()
        {
            var info = Engine.FindOpenTransactions("select 1;\n\nbegin tran;\nbegin tran;\ncommit;\n");
            Assert.Equal(1, info.Count);
            Assert.Equal(3, info.Line);
            Assert.Equal(0, Engine.FindOpenTransactions("select 1;").Line);
        }

        // ---------------------------------------------------------------- execution warnings

        private static QuillEngine EngineWith(params EnvironmentRule[] rules)
        {
            var settings = new QuillSettings();
            settings.EnvironmentRules.AddRange(rules);
            return new QuillEngine(settings, TestProfiles.LowerCaseLeadingCommas());
        }

        [Fact]
        public void NewEnvironmentsWarnOnEverything()
        {
            var env = new EnvironmentDefinition { Name = "Staging" };
            Assert.True(env.WarnOnDelete && env.WarnOnDrop && env.WarnOnTruncate && env.WarnOnUpdate);
            Assert.All(EnvironmentDefinition.Defaults(), e => Assert.True(e.WarnOnDelete && e.WarnOnDrop && e.WarnOnTruncate && e.WarnOnUpdate));
        }

        [Fact]
        public void WarningsFollowTheEnvironment()
        {
            var engine = EngineWith(
                new EnvironmentRule { Server = "PRODSQL01", Database = "*", Environment = "Production" },
                new EnvironmentRule { Server = "DEVSQL01", Database = "*", Environment = "Development" });
            const string sql = "update dbo.Account set Status = 'Inactive';\ntruncate table dbo.ImportStaging;\ndelete from #work;";

            var prod = engine.CheckExecution(sql, "prodsql01", "Shop");
            Assert.Equal(new[] { DestructiveKind.Update, DestructiveKind.Truncate }, prod.Select(w => w.Kind).ToArray());
            Assert.Equal(new[] { 1, 2 }, prod.Select(w => w.Line).ToArray());

            // Every environment warns until its warnings are turned off.
            Assert.Equal(2, engine.CheckExecution(sql, "DEVSQL01", "Shop").Count);
            var dev = engine.Settings.Environments.First(e => e.Name == "Development");
            dev.WarnOnUpdate = dev.WarnOnTruncate = dev.WarnOnDelete = dev.WarnOnDrop = false;
            Assert.Empty(engine.CheckExecution(sql, "DEVSQL01", "Shop"));
            // Unmapped servers fall into "(Not specified)", which warns on everything.
            Assert.Equal(2, engine.CheckExecution(sql, "LAPTOP", "Shop").Count);
            Assert.Equal(2, engine.CheckExecution(sql, "", "").Count);
        }

        [Fact]
        public void NoWarnTagsAndSwitches()
        {
            var engine = EngineWith();
            Assert.Empty(engine.CheckExecution("-- nowarn\ntruncate table dbo.ImportStaging;\n-- endnowarn", "LAPTOP", "Shop"));
            Assert.Single(engine.CheckExecution("-- nowarn\ntruncate table dbo.A;\n-- endnowarn\ntruncate table dbo.B;", "LAPTOP", "Shop"));
            Assert.Empty(engine.CheckExecution("update dbo.Account set Status = 1 where AccountId = 1;", "LAPTOP", "Shop"));

            var off = new QuillSettings();
            off.ExecutionWarnings.Enabled = false;
            Assert.Empty(new QuillEngine(off, TestProfiles.LowerCaseLeadingCommas()).CheckExecution("drop table dbo.Account;", "LAPTOP", "Shop"));

            var small = new QuillSettings();
            small.ExecutionWarnings.MaxScriptSizeKb = 1;
            var big = "drop table dbo.Account;\n" + new string(' ', 2048);
            Assert.Empty(new QuillEngine(small, TestProfiles.LowerCaseLeadingCommas()).CheckExecution(big, "LAPTOP", "Shop"));
        }

        [Fact]
        public void ExcerptIsOneShortLine()
        {
            const string sql = "select 1;\nupdate dbo.Account\n   set Status = 'Inactive',\n       Note = 'x';";
            var w = Engine.FindDestructiveStatements(sql).Single();
            Assert.Equal("update dbo.Account set Status = 'Inactive', Note = 'x';", ExecutionText.Excerpt(sql, w.Offset, w.Length));
            Assert.Equal("update dbo.Account set...", ExecutionText.Excerpt(sql, w.Offset, w.Length, 24));
            Assert.Equal("", ExecutionText.Excerpt(sql, 500, 3));
        }

        [Fact]
        public void DurationLikeTheStatusBar()
        {
            Assert.Equal("0:07", ExecutionText.Duration(TimeSpan.FromSeconds(7.6)));
            Assert.Equal("12:05", ExecutionText.Duration(new TimeSpan(0, 12, 5)));
            Assert.Equal("1:02:09", ExecutionText.Duration(new TimeSpan(1, 2, 9)));
            Assert.Equal("26:00:00", ExecutionText.Duration(TimeSpan.FromHours(26)));
            Assert.Equal("0:00", ExecutionText.Duration(TimeSpan.FromSeconds(-1)));
        }

        // ---------------------------------------------------------------- server messages

        [Fact]
        public void FirstErrorFromMessages()
        {
            const string messages =
                "(3 rows affected)\r\n" +
                "Warning: Null value is eliminated by an aggregate or other SET operation.\r\n" +
                "Msg 0, Level 10, State 1, Line 2\r\nJust information.\r\n" +
                "Msg 208, Level 16, State 1, Line 7 [Batch Start Line 4]\r\nInvalid object name 'dbo.Nope'.\r\n" +
                "Msg 50000, Level 16, State 1, Procedure dbo.uspFail, Line 3 [Batch Start Line 9]\r\nSecond.\r\n" +
                "\r\nCompletion time: 2026-12-11T10:00:00.0000000-05:00\r\n";
            Assert.Equal("Invalid object name 'dbo.Nope'. (Msg 208, line 7)", ExecutionText.FirstError(messages));
            Assert.Equal("Failed. (Msg 50000, line 3)", ExecutionText.FirstError("Msg 50000, Level 16, State 1, Procedure dbo.uspFail, Line 3\nFailed."));
            Assert.Null(ExecutionText.FirstError("Commands completed successfully.\n"));
            Assert.Null(ExecutionText.FirstError(null));
        }

        [Theory]
        [InlineData("exec('delete from dbo.Account')", "DELETE without WHERE on dbo.Account in dynamic SQL (line 1)")]
        [InlineData("execute ('update dbo.Account ' + 'set Name = ''x''')", "UPDATE without WHERE on dbo.Account in dynamic SQL (line 1)")]
        [InlineData("exec sp_executesql N'truncate table dbo.Account'", "TRUNCATE TABLE dbo.Account in dynamic SQL (line 1)")]
        [InlineData("exec sys.sp_executesql @stmt = N'drop table dbo.Account', @params = N''", "DROP dbo.Account in dynamic SQL (line 1)")]
        [InlineData("select 1\nexec('exec(''delete from dbo.Account'')')", "DELETE without WHERE on dbo.Account in dynamic SQL (line 2)")]
        public void DynamicSqlLiteralsAreChecked(string sql, string description)
        {
            var w = Engine.FindDestructiveStatements(sql);
            Assert.Single(w);
            Assert.Equal(description, w[0].Description);
        }

        [Theory]
        [InlineData("exec('delete from dbo.Account where Id = 1')")]
        [InlineData("exec('delete from #t')")]
        [InlineData("exec(@sql)")]
        [InlineData("exec('delete from ' + @table)")]
        [InlineData("exec sp_executesql @sql")]
        [InlineData("-- nowarn\nexec('delete from dbo.Account')\n-- endnowarn")]
        public void DynamicSqlWithoutDangerOrNotLiteralIsQuiet(string sql)
        {
            Assert.Empty(Engine.FindDestructiveStatements(sql));
        }
    }
}

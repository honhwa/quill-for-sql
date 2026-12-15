using System.Collections.Generic;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Quill's built-in snippets: what snippets.json starts with, and what is used while that file does not exist.
    /// Shortcut names follow SQL Complete's default snippets (ssf, selt, SelCount, bt, rt, Begin, Tran, Cursor,
    /// CreateProcedure, DropTable, ...), so the same keystrokes work; camel humps let "cp" find CreateProcedure.
    /// A few short extras (sf, ii, uu, dd, ct, TryCatch) fill gaps. Bodies use lower-case keywords, which
    /// expansion gives the profile's case when keyword case while typing is on; a leading tab is one indent
    /// level of the profile.
    /// </summary>
    public static class SnippetLibrary
    {
        /// <summary>A fresh copy of the built-in set (the objects are mutable, so each caller gets its own).</summary>
        public static List<Snippet> CreateDefaults()
        {
            const SnippetContext Expr = SnippetContext.Expression;
            return new List<Snippet>
            {
                // ---------------------------------------------------------------- queries and DML
                new Snippet("ssf", "SELECT * FROM", Lines(
                    "select",
                    "\t*",
                    "from",
                    "\t$end$")),
                new Snippet("sf", "SELECT ... FROM: the table first, then the columns", "select $end$ from $table$"),
                new Snippet("selt", "SELECT TOP n * FROM", "select top $count:1000$ * from $end$"),
                new Snippet("SelCount", "SELECT COUNT(*) FROM", "select count(*) from $end$"),
                new Snippet("ii", "INSERT INTO", "insert into $end$"),
                new Snippet("InsertInto", "INSERT INTO ... VALUES", Lines(
                    "insert into $table$ ($columns$)",
                    "values ($end$)")),
                new Snippet("uu", "UPDATE ... SET ... WHERE", Lines(
                    "update $table$",
                    "set $column$ = $value$",
                    "where $end$")),
                new Snippet("dd", "DELETE FROM ... WHERE", Lines(
                    "delete from $table$",
                    "where $end$")),
                new Snippet("DeleteFrom", "DELETE FROM ... WHERE", Lines(
                    "delete from $table$",
                    "where $end$")),
                new Snippet("IfExists", "IF EXISTS (SELECT ...) BEGIN ... END", Lines(
                    "if exists (select * from $table$ where $condition$)",
                    "begin",
                    "\t$end$",
                    "end")),
                new Snippet("CTE", "Common table expression", Lines(
                    "with $name:cte$",
                    "as",
                    "(",
                    "\tselect $end$",
                    "\tfrom $table$",
                    ")",
                    "select *",
                    "from $name$;")),
                new Snippet("RecursiveCTE", "Recursive common table expression", Lines(
                    "with $name:cte$",
                    "as",
                    "(",
                    "\tselect $columns$",
                    "\tfrom $table$",
                    "\twhere $anchor_condition$",
                    "\tunion all",
                    "\tselect $end$",
                    "\tfrom $table$ as t",
                    "\t\tjoin $name$ as c on $join_condition$",
                    ")",
                    "select *",
                    "from $name$;")),
                new Snippet("DynamicSQL", "Run dynamic SQL with sp_executesql", Lines(
                    "declare @sql nvarchar(max) = N'$end$';",
                    "",
                    "exec sys.sp_executesql @sql;")),

                // ---------------------------------------------------------------- transactions and control flow
                new Snippet("bt", "BEGIN TRANSACTION", "begin transaction"),
                new Snippet("ct", "COMMIT TRANSACTION", "commit transaction"),
                new Snippet("rt", "ROLLBACK TRANSACTION", "rollback transaction"),
                new Snippet("Tran", "Transaction in TRY ... CATCH, rolled back on error", Lines(
                    "begin try",
                    "\tbegin transaction;",
                    "",
                    "\t$end$",
                    "",
                    "\tcommit transaction;",
                    "end try",
                    "begin catch",
                    "\tif @@trancount > 0",
                    "\t\trollback transaction;",
                    "",
                    "\tthrow;",
                    "end catch;")),
                new Snippet("TryCatch", "BEGIN TRY ... END TRY BEGIN CATCH ... END CATCH", Lines(
                    "begin try",
                    "\t$end$",
                    "end try",
                    "begin catch",
                    "\tthrow;",
                    "end catch;")),
                new Snippet("Begin", "BEGIN ... END block", Lines(
                    "begin",
                    "\t$end$",
                    "end")),
                new Snippet("If", "IF ... BEGIN ... END", Lines(
                    "if $condition$",
                    "begin",
                    "\t$end$",
                    "end")),
                new Snippet("While", "WHILE loop", Lines(
                    "while $condition$",
                    "begin",
                    "\t$end$",
                    "end")),
                new Snippet("Cursor", "Read-only cursor loop", Lines(
                    "declare @$variable:id$ $type:int$;",
                    "",
                    "declare $cursor:cur$ cursor local fast_forward for",
                    "\tselect $column$",
                    "\tfrom $table$;",
                    "",
                    "open $cursor$;",
                    "",
                    "fetch next from $cursor$ into @$variable$;",
                    "",
                    "while @@fetch_status = 0",
                    "begin",
                    "\t$end$",
                    "",
                    "\tfetch next from $cursor$ into @$variable$;",
                    "end",
                    "",
                    "close $cursor$;",
                    "deallocate $cursor$;")),

                // ---------------------------------------------------------------- create
                new Snippet("CreateTable", "CREATE TABLE", Lines(
                    "create table $schema:dbo$.$table$",
                    "(",
                    "\t$end$",
                    ");")),
                new Snippet("CreateTempTable", "CREATE TABLE #temp", Lines(
                    "create table #$table:temp$",
                    "(",
                    "\t$end$",
                    ");")),
                new Snippet("DeclareTable", "DECLARE @table TABLE", Lines(
                    "declare @$table:t$ table",
                    "(",
                    "\t$end$",
                    ");")),
                new Snippet("CreateProcedure", "CREATE PROCEDURE", Lines(
                    "create procedure $schema:dbo$.$name$",
                    "\t@$parameter:id$ int",
                    "as",
                    "begin",
                    "\tset nocount on;",
                    "",
                    "\t$end$",
                    "end")),
                new Snippet("CreateFunction", "CREATE FUNCTION returning a scalar", Lines(
                    "create function $schema:dbo$.$name$",
                    "(",
                    "\t@$parameter:id$ int",
                    ")",
                    "returns $type:int$",
                    "as",
                    "begin",
                    "\t$end$",
                    "",
                    "\treturn null;",
                    "end")),
                new Snippet("CreateInlineTableFunction", "CREATE FUNCTION returning a table (inline)", Lines(
                    "create function $schema:dbo$.$name$",
                    "(",
                    "\t@$parameter:id$ int",
                    ")",
                    "returns table",
                    "as",
                    "return",
                    "(",
                    "\tselect $end$",
                    ");")),
                new Snippet("CreateMultiTableFunction", "CREATE FUNCTION returning a table variable (multi-statement)", Lines(
                    "create function $schema:dbo$.$name$",
                    "(",
                    "\t@$parameter:id$ int",
                    ")",
                    "returns @result table",
                    "(",
                    "\t$columns:id int$",
                    ")",
                    "as",
                    "begin",
                    "\t$end$",
                    "",
                    "\treturn;",
                    "end")),
                new Snippet("CreateView", "CREATE VIEW", Lines(
                    "create view $schema:dbo$.$name$",
                    "as",
                    "select $end$")),
                new Snippet("CreateTrigger", "CREATE TRIGGER", Lines(
                    "create trigger $schema:dbo$.$name$",
                    "on $schema$.$table$",
                    "after $events:insert, update$",
                    "as",
                    "begin",
                    "\tset nocount on;",
                    "",
                    "\t$end$",
                    "end")),
                new Snippet("CreateIndex", "CREATE INDEX", Lines(
                    "create $kind:nonclustered$ index $name$",
                    "on $schema:dbo$.$table$ ($columns$);")),

                // ---------------------------------------------------------------- alter and drop
                new Snippet("AddColumn", "ALTER TABLE ... ADD a column", Lines(
                    "alter table $schema:dbo$.$table$",
                    "add $column$ $type:int$ null;")),
                new Snippet("AddConstraint", "ALTER TABLE ... ADD CONSTRAINT", Lines(
                    "alter table $schema:dbo$.$table$",
                    "add constraint $name$ $end$;")),
                new Snippet("DropTable", "DROP TABLE IF EXISTS", "drop table if exists $schema:dbo$.$table$;"),
                new Snippet("DropTempTable", "DROP TABLE IF EXISTS #temp", "drop table if exists #$table:temp$;"),
                new Snippet("DropProcedure", "DROP PROCEDURE IF EXISTS", "drop procedure if exists $schema:dbo$.$name$;"),
                new Snippet("DropFunction", "DROP FUNCTION IF EXISTS", "drop function if exists $schema:dbo$.$name$;"),
                new Snippet("DropView", "DROP VIEW IF EXISTS", "drop view if exists $schema:dbo$.$name$;"),
                new Snippet("DropTrigger", "DROP TRIGGER IF EXISTS", "drop trigger if exists $schema:dbo$.$name$;"),

                // ---------------------------------------------------------------- expressions
                new Snippet("Case", "CASE expression", "case when $condition$ then $result$ else $end$ end", Expr),
                new Snippet("RowNumber", "ROW_NUMBER() OVER (ORDER BY ...)", "row_number() over (order by $column$) as $alias:rn$", Expr),
            };
        }

        private static string Lines(params string[] lines) => string.Join("\n", lines);
    }
}

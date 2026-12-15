# Roadmap

Status of each feature. "Done" means implemented and covered by tests or checked by hand; "Not
started" means only the settings model exists.

## Formatting (phase 1)

| Feature | Status | Notes |
| --- | --- | --- |
| Format Document (Ctrl+K, Ctrl+D; vim `gg=G`) | Done | Batches split at GO / SQLCMD lines; a batch with syntax errors is skipped (or the whole format aborts, per `onSyntaxError`) |
| Format Selection (Ctrl+K, Ctrl+F; vim `=`) | Done | A selection that is exactly one unit inside a statement (subquery, UNION member, CTE body, CASE, clause, select list) formats just that unit; other selections format just the lines they touch, or whole statements when those lines are whole statements (`rangeMode: "WholeStatements"` always formats whole statements) |
| Format Current Statement (Ctrl+K, Ctrl+J; vim `==`) | Done | Innermost statement at the caret, spliced into place; if the batch does not parse, the blank-line paragraph around the caret is tried on its own |
| Format on `;` | Done in Core and VS Code; SSMS hook in place | Quiet: does nothing until the statement parses |
| Format on paste | SSMS only | |
| Profile options (SELECT, subqueries, DML, MERGE, CASE, DECLARE, EXEC, routines, triggers, views, CREATE TABLE, control flow, spacing, lists, text case) | Done | Built-in defaults are the common T-SQL style (upper case, trailing commas); `FormatProfile.LowerCaseLeadingCommas()` is the other built-in style; `quill import-devart` converts a dbForge profile |
| `noformat` / `endnoformat` regions | Done | |
| Self-check | Done | Output is re-lexed and compared with the input; a mismatch leaves the batch unchanged and reports it |
| Line-level `==` (format one line of a statement) | Done | Format Selection over lines that are not whole statements formats just those lines (`FormatLines`) |
| Text case "Identifier: as in database" | Done in Core (tests); SSMS passes the names completion has already loaded | Unknown, ambiguous or temp/CTE/derived names keep their case; formatting never waits for metadata |
| Keyword case while typing | Done in Core (tests); SSMS written, not yet run there; VS Code through on-type formatting (`editor.formatOnType`) | Reserved words always; non-reserved words only where they cannot be a name; its own undo step in SSMS |
| COMPUTE clause, Labels indent style, CREATE TABLE storage-option stacking, trigger event stacking, MERGE TOP/WITH hints | Done (tests, imported from SQL Complete profiles) | Labels now sit one indent left of the code around them, as the lower-case profile asks |

Known differences from SQL Complete are tracked by the fixed-point test: SQL Complete output saved
in `tests/golden/private/` (git-ignored) must come back unchanged from Quill.

## Phase 2: editor features

| Feature | Status |
| --- | --- |
| Completion: tables, views, procedures, functions, columns (through aliases, CTEs, derived tables, #temp, @table), schemas, databases, variables, EXEC parameters, keywords | Done in Core (tests + `quill complete` against a live server); SSMS host written, **not yet run inside SSMS** |
| Completion outside queries: GRANT / DENY / REVOKE (permissions, the securable after ON by permission, `SCHEMA::` and other classes, users and roles after TO / FROM / AS), ALTER ROLE ... ADD MEMBER, ALTER AUTHORIZATION, CREATE SCHEMA ... AUTHORIZATION, DROP (IF EXISTS, lists, INDEX ... ON, SCHEMA, USER, ROLE, DATABASE), ALTER TABLE (DROP / ALTER COLUMN, key columns, REFERENCES, triggers, SWITCH TO), CREATE INDEX / STATISTICS (table, columns, INCLUDE, WHERE), ALTER INDEX, UPDATE STATISTICS, ENABLE / DISABLE / CREATE TRIGGER ... ON, ALTER SCHEMA ... TRANSFER, CREATE SYNONYM ... FOR, BACKUP / RESTORE / ALTER DATABASE, MERGE ... INSERT (columns), `inserted.` / `deleted.` (OUTPUT and trigger bodies), names in strings (OBJECT_ID, COL_LENGTH, sp_help and similar, sp_rename, DBCC CHECKIDENT, EXECUTE AS USER, sp_addrolemember) | Done in Core (tests); users and roles load from sys.database_principals with the rest; **not yet run against a live server or inside SSMS** |
| JOIN suggestions from foreign keys (after JOIN, and after ON), reverse-order setting | Done (same status); without a foreign key, from names and types (`JoinNaming`: a column named after a table plus Id, Guid, Uid, Key, No or Code, in any case style (`OrderId`, `order_id`, `Order_Guid`), points at the column of that table with a matching type: the key, the same name, or another column named after the table, so a guid `OrderId` joins `Order.OrderId` and a bigint one joins `Order.Id`; after ON also prefixed names like `FromShipmentId`), then same-named key columns (never `Id = Id`, never a number against a string). Tooltip columns show foreign keys and what they point at, with a legend |
| Alias generation on commit (initials, ignored prefixes, custom rules, AS, bracketed keywords) | Done (same status) |
| Tab: `*` / `alias.*` to the column list; the statement is then formatted with the profile (stacked by hand if it does not parse yet) | Done (same status) |
| Tab: `alter procedure name` (also function, view, trigger) to the stored definition | Done (same status) |
| Tab: `exec proc` (also `exec @rc = proc`, qualified and bracketed names) to its parameters, each set to its default from the definition (null when it has none, DEFAULT when it cannot be read, `@p = @p output` for OUTPUT), laid out by the profile; SSMS hint "Press Tab to insert the parameters", VS Code list item "Insert the parameters" | Done in Core and the language server (tests); SSMS written, **not yet run inside SSMS** |
| Database metadata cache (background load, refresh on schema change, Refresh Suggestions command) | Done in SSMS and in the language server |
| Snippets (SQL Complete's shortcut names, `snippets.json`, placeholders with Tab / Shift+Tab, Snippets page in Quill Settings, New Snippet from Selection, `quill import-snippets` for `.snippet` files) | Done in Core (tests); SSMS written, **not yet run inside SSMS**; VS Code inserts them with tab stops |
| Parameter info (EXEC, user functions, ~150 built-ins; Ctrl+Shift+Space) | Done in Core (tests, `quill signature`); SSMS written, not yet run there; VS Code not started |
| Highlight occurrences (aliases, columns, variables, temp tables, objects; color in Fonts and Colors) | Done in Core (tests, `quill occurrences`); SSMS written, not yet run there; VS Code not started |
| Rename a table alias (`AliasRename`: references bound by scope, so subqueries and CTE bodies with their own alias, UNION members and other statements are left alone, correlated subqueries and APPLY bodies follow; names that are taken, malformed or would capture another reference are refused). SSMS: type over the declaration and "Tab: rename c to cu (n references)" (`completion.aliasRenameHint`); VS Code: F2 | Done in Core and the language server (tests); SSMS written, **not yet run inside SSMS**; VS Code not yet run in a real editor |
| Completion in VS Code / ADS (connection from the mssql extension, ADS, `quill.connections` or Set Connection) | Done; protocol smoke test and a live check pass; not yet loaded in a real editor (the mssql API was written from memory) |
| Execution warnings dialog (DELETE/UPDATE without WHERE, TRUNCATE, DROP) per environment | Analyzer done in Core and `quill check`; SSMS dialog hooked on Query.Execute through DTE, not yet run there |
| Notifications: long-running query toast, open transaction reminder | Done in Core (tests); SSMS written, not yet run there |
| Execution history (JSON lines per month, search window, Open in New Query, Import from SQL Complete) | Store done (tests; import checked against the real SQL Complete history in a temp folder); SSMS window not yet run there |
| SSMS window caption and tab caption templates | Template engine done (tests); SSMS written, not yet run there |
| Tab colors per environment (tab tint and stripe, query status bar, editor bar fallback) | SSMS written, not yet run there |
| Tabs: names for untitled windows from their SQL (keep with a double-click, rename, SSMS's name), Quill's tab list (last worked, filter on SQL, preview, other windows, replaces the window list button), reopen closed windows (Ctrl+Shift+T), windows back after SSMS ends | Core done (tests); SSMS written, **not yet run inside SSMS** |
| Result grid summary bar, Copy Results as CSV (Quill menu and grid context menu) | Done in Core (tests); grid access checked against SSMS 17's and 19's grid control outside SSMS; not yet run inside SSMS |
| Updates from GitHub releases (check on start and daily or weekly, notification, Check for Updates, download with SHA-256 check, Setup `/update` waits for SSMS to close) | Core done (tests); SSMS and Setup written, not yet run end to end (needs a release newer than the installed version) |
| CRUD procedure generation (Quill > Generate CRUD Procedures, `quill crud`) | Done in Core (tests; all tables of a real database generate and parse); SSMS command not yet run there |
| vim-surround for VsVim in SSMS 21/22 (`ys{motion}{char}`, `yss`, `ds`, `cs`, visual `S`; `vim.surround`) | Done in Core (`Quill.Core.Vim`, tests); the VsVim members it uses were checked against VsVim 2.11's Vim.Core; not yet run inside SSMS. `.` does not repeat a surround |

Follow-ups: SQL Complete's Object Explorer server colors; CRUD from the Object Explorer context menu and
temporal (GENERATED ALWAYS) columns; parameter info and highlights in VS Code; one shared "new query window"
helper (CRUD and history each have one); dark theme colors for the history window and the summary bar.

## Hosts

| Host | Status |
| --- | --- |
| SSMS 17-22 (`src/Quill.Ssms`) | Loads in SSMS 19 (the Quill menu appears); features not yet confirmed there |
| VS Code / Azure Data Studio (`src/Quill.LanguageServer`, `hosts/vscode`) | Protocol smoke test passes; not yet loaded in a real editor |
| CLI (`src/Quill.Cli`) | Done |
| Installer (`src/Quill.Setup`, `artifacts\Quill-Setup.exe`) | Builds; detection and file operations checked against a fake SSMS folder; not yet run elevated |

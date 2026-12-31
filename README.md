# Quill for SQL

[![CodeQL](https://github.com/ianwitherow/quill-for-sql/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/ianwitherow/quill-for-sql/actions/workflows/github-code-scanning/codeql)
[![Latest release](https://img.shields.io/github/v/release/ianwitherow/quill-for-sql)](https://github.com/ianwitherow/quill-for-sql/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

Quill formats T-SQL, completes it as you type, and expands snippets. It runs in SQL Server Management
Studio 17 through 22, and in VS Code and Azure Data Studio.

https://github.com/user-attachments/assets/ce70de50-006a-4783-b08c-5d89ba0a0862

<sub>Snippets, table completion with an alias, Tab on * for the column list, Tab after ALTER PROCEDURE for
the definition, and Format Document. Drawn from Quill's real output with a made-up database, not a screen
recording ([how](tools/demo)).</sub>

## Features

### Formatting

- Format the whole document (Ctrl+K, Ctrl+D), the selection (Ctrl+K, Ctrl+F) or the statement under the
  cursor (Ctrl+K, Ctrl+J). Select a subquery, a CASE or a WHERE clause and only that part changes.
- Format each statement as you finish it with `;`, and SQL as you paste it, if you like.
- Keywords take your preferred case as you type.
- Your style is a profile, with options for every kind of statement. Quill Settings shows each change on
  your own query as you make it.
- Already have SQL laid out the way you like? Paste it into **Match my style** in Quill Settings, and
  Quill finds the settings that lay it out the same way, ready to save as a profile.
- Quill checks every result against your original SQL. If anything changed besides spacing, line
  breaks and letter case, it leaves that batch alone.
- Anything between `-- noformat` and `-- endnoformat` stays exactly as you wrote it.
- vim's `=` works too, in ViEmu and VsVim: `==`, `=ip`, `gg=G`.

![Quill Settings: formatting options with a live preview of a query](docs/media/settings-formatting.png)

### Completion

- Tables, views, procedures, functions and columns, including through aliases, CTEs, derived tables,
  temp tables and table variables.
- After JOIN, tables related to the ones you already have come first. Pick one and its ON conditions
  follow, from foreign keys or from column names where there are none.
- An alias for each table you pick, following your rules.
- Tab after `*` or `c.*` replaces it with the column list.
- Tab after `ALTER PROCEDURE name` (or a function, view or trigger) brings in its current definition.
- Tab after `EXEC ProcName` fills in every parameter, with its default value.
- In SSMS, rest the mouse on a table, view, procedure or function name to see its columns, keys and
  row count. The copy button at the top right copies the columns as definitions for a temp table.
- Completion works beyond queries too: GRANT, DENY and REVOKE (objects, schemas, users and roles), DROP,
  ALTER TABLE, CREATE INDEX, triggers and synonyms, and names inside `OBJECT_ID('...')` and `sp_help '...'`.
- Parameter info for procedures, functions and about 150 built-in functions (Ctrl+Shift+Space).
- Every use of the alias, column or variable under the cursor is highlighted. To rename an alias, type
  over it where it's declared and press Tab. Edit something else first and the offer comes back when
  you return to the alias.

https://github.com/user-attachments/assets/3700c7dc-ecf5-4ac7-9fdf-00578b0c2e09

### Snippets

- Type a shortcut and press Tab: `ssf` becomes `SELECT * FROM`, and `Tran` a transaction inside
  TRY...CATCH. About 40 come built in.
- Tab and Shift+Tab move between the blanks to fill in.
- Add your own on the Snippets page of Quill Settings, or select some SQL and choose Tools > Quill > New
  Snippet from Selection.

![Quill Settings: the Snippets page](docs/media/settings-snippets.png)

### Safety

- Quill asks before you run a DELETE or UPDATE without a WHERE clause, a TRUNCATE or a DROP, on the
  servers you choose.
- Query tabs take the color of their environment, so production never looks like a sandbox, and can start
  with its badge (PROD, DEV, or the server's name).
- Tab and window titles show the server and database. Hover over a tab for its server, database,
  login, environment and file, one to a line, and the first lines of its SQL.
- Quill tells you when a long query finishes, and reminds you about open transactions.

![Quill Settings: environments, their colors, badges and warnings](docs/media/settings-environments.png)

### Only in SSMS

- **Tabs:** untitled windows are named after their SQL. The tab list (Ctrl+K, Ctrl+T) finds any window,
  open or closed, by its name, server or the SQL inside, with a preview of each. Ctrl+Tab switches
  windows with the same list, so you see each one's SQL as you go. Ctrl+Shift+T reopens the
  last one you closed, and if SSMS ends with windows open, Quill offers them back at the next start.
  You can also skip the "Save changes?" prompt for untitled windows, when you close a window, when
  SSMS closes, or both: Quill keeps their SQL, so Ctrl+Shift+T or the next start brings them back.

  https://github.com/user-attachments/assets/c46892e6-f4a5-473e-b8ac-881624df80db

- **Query history:** every query you run, searchable, and back in a new window with one click
  (Tools > Quill > Execution History).

  https://github.com/user-attachments/assets/3042063b-ffeb-47db-ab12-6229802ae0a7

- **Find in Database:** search a server's tables, views, procedures, functions, triggers, keys and
  Agent jobs by name, by the SQL inside them, or by their columns, as you type: every procedure that
  uses a column, or the comment you half remember. Each result shows the line it matched; the preview
  marks every match (F3 steps through them), and Enter opens the object in a new query window on the
  same database, as ALTER, with the match selected. Options for case, whole words and wildcards.
  Tools > Quill > Find in Database (or right-click > Quill in a query window) starts with the selected
  text or the name at the caret, and your recent searches are a click away. Right-click a result to
  show it in Object Explorer.
- **Script CREATE:** right-click the name of a table, view, procedure or function in a query window
  for its CREATE script in a new query window, the same as SSMS's Script Table as > CREATE To writes it
  (formatted your way), without finding the object in Object Explorer first.
- **Show in Object Explorer:** press F12 on the name of a table, view, procedure or function in a query
  window (`gd` or `Ctrl+]` with VsVim, or right-click it) to open the folders down to it in Object
  Explorer and select it.
- **Compare Schemas:** bring one database up to date with another, such as your local copy with the
  shared development server (pick from the servers you're connected to, or from My Servers, which
  connects for you). Tools > Quill > Compare Schemas lists every table, view, procedure,
  function and type that differs, with each one's source and target side by side and the changed
  lines marked (on the scroll bar too). Check the ones you want, one at a time, a group at a time or
  by selecting rows (nothing is dropped unless you check it); anything they depend on is checked
  with them. Changes only in comments, spacing or letter case are left out unless you ask for them,
  and comparing again keeps what you checked. Script opens the update in a new query window on the
  target, ready to review and run. It handles the awkward cases for you: changing a table type drops and re-creates
  the procedures that use it, and a table that has to be rebuilt keeps its rows. The whole update runs
  in one transaction, so if anything fails, nothing changes. It uses the same compare engine as
  Visual Studio's Schema Compare, which comes with SSMS 19 and later.
- **My Servers:** the servers you use most, one click away on the toolbar, under names you choose
  (such as Cloud Prod). Each can connect when SSMS starts, open a query window on your database
  (and select it in Object Explorer) whenever you connect, and give its databases (all of them, or
  the ones you list) an environment. A wildcard such as `*-prod` gives every server it matches an environment.
  A server registered in SSMS keeps its own sign-in and connection options.
- **Results:** sum, average, min, max and count of the selected cells, Copy Results as CSV, and the
  mouse's horizontal wheel scrolls the grid sideways.
- **Paste as INSERT:** copy rows from a results grid (with headers, for the column names), a
  spreadsheet or a text editor (tabs or spaces between the columns), then right-click in a query
  window. Paste as INSERT writes them as INSERT statements: pick the table from the connected
  database (a table that has every column you copied is picked for you), and its columns give the
  types; identity and computed columns are left out. Type a #name instead and Quill creates the
  temp table too, with a type for each column worked out from its values. Either way, a preview of
  the rows lets you rename a column, leave it out, or change its type (is a column of 0s and 1s a
  bit or a number?).
- **CRUD procedures:** select, insert, update and delete procedures for a table, from templates you can
  edit.
- **vim-surround** for VsVim, in SSMS 21 and 22.
- **Updates:** Quill tells you when a new version is out, and installs it when you say so.

VS Code and Azure Data Studio get formatting, completion, snippets and alias rename (F2).

## Install

1. Download `Quill-Setup.exe` from the [latest release](https://github.com/ianwitherow/quill-for-sql/releases/latest).
2. Close SSMS and run it. Setup lists every SSMS, VS Code and Azure Data Studio on the machine; pick the
   ones you want.
3. If Windows says it protected your PC, choose **More info**, then **Run anyway**. Windows shows this
   for programs that aren't code-signed.

In SSMS, everything is under **Tools > Quill**. VS Code and Azure Data Studio need the .NET 8 runtime;
[hosts/vscode/README.md](hosts/vscode/README.md) shows how to make Quill the SQL formatter there.

To uninstall, run Setup again and choose **Uninstall**.

## Settings

**Tools > Quill > Settings** opens Quill Settings, which covers everything. The files behind it live in
`%APPDATA%\Quill`: `settings.json`, `snippets.json` and a `profiles` folder. Every editor reads the same
files, and changes take effect as soon as they're saved.

**Export** and **Import**, under the list of pages, put your settings, My Servers, formatting profiles and
snippets into one file and back: a backup, a move to another computer, or your style to share with your
team. You choose what goes in, so a shared file can leave out your server names. Before an import, Quill
copies what you have to a `backups` folder next to your settings.

## Privacy

Quill doesn't collect anything about you or your SQL, and doesn't send anything anywhere, with one
exception: Quill for SSMS asks GitHub for the latest Quill release when SSMS starts and once a day. That
request contains nothing about you beyond what any web request does (see
[GitHub's privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)).
Turn it off in Quill Settings > Updates. Quill also reads object names from the SQL Servers you connect
to, for completion, and their SQL when you use Find in Database; that stays on your machine.

## Building

You need Windows, the .NET 10 SDK, the .NET 8 runtime (for the tests) and Node.js.

```
cd hosts/vscode && npm ci && npm run package && cd ../..
dotnet build Quill.slnx -c Release
dotnet test tests/Quill.Core.Tests -c Release
```

The build writes `artifacts\Quill-Setup.exe`, with everything in it. Run it as administrator with SSMS
closed.

- `src/Quill.Cli` runs the same engine from the command line: `quill format`, `quill check`,
  `quill complete` and more. Run it with no arguments for the list.
- `tools/demo/make-demo.sh` redraws the demos above from the current code.
- [docs/RELEASING.md](docs/RELEASING.md) covers releases.
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) explains how Quill fits together, and
  [docs/ROADMAP.md](docs/ROADMAP.md) lists every feature and its status.

## License

[MIT](LICENSE)

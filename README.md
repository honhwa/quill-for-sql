# Quill for SQL

[![CodeQL](https://github.com/ianwitherow/quill-for-sql/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/ianwitherow/quill-for-sql/actions/workflows/github-code-scanning/codeql)
[![Latest release](https://img.shields.io/github/v/release/ianwitherow/quill-for-sql)](https://github.com/ianwitherow/quill-for-sql/releases/latest)

T-SQL formatting and IntelliSense for SQL Server Management Studio 17 through 22, with the same engine
in VS Code and Azure Data Studio. Inside the apps it is just called Quill.

![Snippets, table completion with an alias, Tab on * to the column list, Tab after ALTER PROCEDURE to the definition, and Format Document](docs/media/quill-demo.gif)

<sub>Drawn from Quill's own output against a made-up database by [tools/demo](tools/demo), not recorded in SSMS.
Also as [MP4](docs/media/quill-demo.mp4).</sub>

## What it does

### Formatting

- **Format Document** (Ctrl+K, Ctrl+D), **Format Selection** (Ctrl+K, Ctrl+F) and **Format Current
  Statement** (Ctrl+K, Ctrl+J). Select one piece of a statement, such as a subquery, a CASE or a WHERE
  clause, and only that piece is formatted.
- Can also format as you type `;` and when you paste, and fixes keyword case as you type.
- One profile describes your style, with options for every kind of statement. Quill Settings edits it
  with a live preview.
- It never changes what your SQL means. Every result is read back and compared with the original, and a
  batch that doesn't match is left as it was. Code between `-- noformat` and `-- endnoformat` is never
  touched.
- Works with vim: `==`, `=ip` and `gg=G` in ViEmu or VsVim format by statement.

![Quill Settings: formatting options with a live preview of the query](docs/media/settings-formatting.png)

### Completion

- Tables, views, procedures, functions and columns, through aliases, CTEs, derived tables, temp tables
  and table variables.
- JOIN suggestions from foreign keys, or from column names when there are none.
- Picks an alias for each table you add, by your rules.
- Tab on `*` or `c.*` turns it into the column list.
- Tab after `alter procedure Name` (or function, view, trigger) brings in its current definition.
- Parameter info for procedures, your functions and about 150 built-ins (Ctrl+Shift+Space).
- Highlights every use of the alias, column or variable under the caret. Type over an alias where it is
  declared and Tab renames it through the statement.

### Snippets

- Type a shortcut and press Tab: `ssf` is `select * from`, `Tran` is a transaction in TRY ... CATCH, and
  there are about 40 more.
- Placeholders you fill in with Tab and Shift+Tab.
- Write your own on the Snippets page of Quill Settings, or select some SQL and use Tools > Quill > New
  Snippet from Selection.

![Quill Settings: the Snippets page](docs/media/settings-snippets.png)

### Safety

- Asks before running a DELETE or UPDATE without WHERE, a TRUNCATE or a DROP, on the environments you
  choose.
- Colors query tabs by environment, so production never looks like a sandbox, and shows server and
  database in tab and window titles.
- Tells you when a long query finishes, and reminds you of open transactions.

![Quill Settings: environments, their colors and warnings, and which servers are which](docs/media/settings-environments.png)

### More in SSMS

- **Tabs:** untitled windows get names from their SQL, a searchable tab list with a preview,
  Ctrl+Shift+T reopens closed windows, and your windows come back after SSMS restarts.
- **Query history:** every query you run, searchable, and back in a new window with one click.
- **Results:** sum, average, min, max and count of the selected cells, and Copy Results as CSV.
- **CRUD procedures:** select, insert, update and delete procedures for a table, from templates you can
  change.
- **vim-surround** for VsVim in SSMS 21 and 22.
- **Updates** itself from GitHub releases.

VS Code and Azure Data Studio get formatting, completion, snippets and alias rename (F2). The rest is
SSMS only.

## Install

1. Download `Quill-Setup.exe` from the [latest release](https://github.com/ianwitherow/quill-for-sql/releases/latest).
2. Close SSMS and run it. It asks for admin rights, finds every SSMS 17-22, VS Code and Azure Data
   Studio on the machine, and lets you pick.
3. Setup isn't code-signed, so Windows may say it protected your PC: choose **More info**, then **Run
   anyway**.

In SSMS everything is under **Tools > Quill**. The VS Code / Azure Data Studio part needs the .NET 8
runtime; [hosts/vscode/README.md](hosts/vscode/README.md) shows how to make Quill the SQL formatter
there.

To remove Quill, run Setup again and choose **Uninstall**.

## Settings

Everything lives in `%APPDATA%\Quill`: `settings.json`, `snippets.json` and `profiles\<name>.json`.
Every host reads the same files, and a change applies as soon as it is saved. **Tools > Quill >
Settings...** edits all of it, with a preview of the formatter on your own query.

## Build

```
dotnet build Quill.slnx -c Release
```

This builds the SSMS extensions, the language server and `artifacts\Quill-Setup.exe`. To rebuild the
VS Code package, run `npm run package` in `hosts/vscode` first. Tests:

```
dotnet test tests/Quill.Core.Tests -c Release
```

`tools/demo/make-demo.sh` redraws the demo at the top of this page from the current engine.

`src/Quill.Cli` is a command-line front end to the same engine (`quill format`, `quill check`,
`quill complete`, `quill crud` and more; run it without arguments for the list).

A Release build on the author's machine also embeds personal extras (vimrc, VsVim, fonts, SSMS look
and options, from `tools/collect-personal.ps1`); `-p:QuillPersonal=false` leaves them out.

## Release

```
tools/release.sh 0.3.0
```

From WSL on main: sets the version, rebuilds the VS Code package, builds and tests, tags, pushes, and
publishes a GitHub release whose one asset is the shareable `Quill-Setup.exe`. The personal build is
written to `artifacts/release/Quill-Setup-Personal.exe` and never uploaded.

## More

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): how it fits together, per host
- [docs/ROADMAP.md](docs/ROADMAP.md): features and their status

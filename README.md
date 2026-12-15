# Quill for SQL

[![CodeQL](https://github.com/ianwitherow/quill-for-sql/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/ianwitherow/quill-for-sql/actions/workflows/github-code-scanning/codeql)
[![Latest release](https://img.shields.io/github/v/release/ianwitherow/quill-for-sql)](https://github.com/ianwitherow/quill-for-sql/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

Quill formats T-SQL, completes it as you type, and expands snippets. It runs in SQL Server Management
Studio 17 through 22, and in VS Code and Azure Data Studio.

https://github.com/user-attachments/assets/9d153578-6b8b-47f9-ac6b-ac1afed07c07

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
- JOIN conditions from foreign keys, or from column names where there are none.
- An alias for each table you pick, following your rules.
- Tab after `*` or `c.*` replaces it with the column list.
- Tab after `ALTER PROCEDURE name` (or a function, view or trigger) brings in its current definition.
- Tab after `EXEC ProcName` fills in every parameter, with its default value.
- Completion works beyond queries too: GRANT, DENY and REVOKE (objects, schemas, users and roles), DROP,
  ALTER TABLE, CREATE INDEX, triggers and synonyms, and names inside `OBJECT_ID('...')` and `sp_help '...'`.
- Parameter info for procedures, functions and about 150 built-in functions (Ctrl+Shift+Space).
- Every use of the alias, column or variable under the cursor is highlighted. To rename an alias, type
  over it where it's declared and press Tab.

https://github.com/user-attachments/assets/099e20b3-3df1-4b3e-873e-729b88b8cb66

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
- Query tabs take the color of their environment, so production never looks like a sandbox.
- Tab and window titles show the server and database.
- Quill tells you when a long query finishes, and reminds you about open transactions.

![Quill Settings: environments, their colors and warnings, and which servers belong to each](docs/media/settings-environments.png)

### Only in SSMS

- **Tabs:** untitled windows are named after their SQL. The tab list (Ctrl+K, Ctrl+T) finds any window,
  open or closed, by its name, server or the SQL inside, with a preview of each. Ctrl+Shift+T reopens the
  last one you closed, and if SSMS ends with windows open, Quill offers them back at the next start.
  You can also have SSMS close without asking to save untitled windows: Quill keeps their SQL and
  offers them back the same way.

  https://github.com/user-attachments/assets/0ee13887-b320-4471-a408-9b0e764645dd

- **Query history:** every query you run, searchable, and back in a new window with one click
  (Tools > Quill > Execution History).

  https://github.com/user-attachments/assets/4ffd29d3-60e9-4ba5-8936-8f6cce9ff00d

- **My Servers:** the servers you use most, one click away on the toolbar. Each can connect when SSMS
  starts, and open a query window on your database (and select it in Object Explorer) whenever you
  connect. A server registered in SSMS keeps its own sign-in and connection options.
- **Results:** sum, average, min, max and count of the selected cells, and Copy Results as CSV.
- **CRUD procedures:** select, insert, update and delete procedures for a table, from templates you can
  edit.
- **vim-surround** for VsVim, in SSMS 21 and 22.
- **Updates:** Quill tells you when a new version is out, and installs it when you say so.

VS Code and Azure Data Studio get formatting, completion, snippets and alias rename (F2).

## Install

1. Download `Quill-Setup.exe` from the [latest release](https://github.com/ianwitherow/quill-for-sql/releases/latest).
2. Close SSMS and run it. Setup lists every SSMS, VS Code and Azure Data Studio on the machine; pick the
   ones you want.
3. If Windows says it protected your PC, choose **More info**, then **Run anyway**. That's because the
   file isn't signed yet (see [Code signing policy](#code-signing-policy)).

In SSMS, everything is under **Tools > Quill**. VS Code and Azure Data Studio need the .NET 8 runtime;
[hosts/vscode/README.md](hosts/vscode/README.md) shows how to make Quill the SQL formatter there.

To uninstall, run Setup again and choose **Uninstall**.

## Settings

**Tools > Quill > Settings** opens Quill Settings, which covers everything. The files behind it live in
`%APPDATA%\Quill`: `settings.json`, `snippets.json` and a `profiles` folder. Every editor reads the same
files, and changes take effect as soon as they're saved.

## Privacy

Quill doesn't collect anything about you or your SQL, and doesn't send anything anywhere, with one
exception: Quill for SSMS asks GitHub for the latest Quill release when SSMS starts and once a day. That
request contains nothing about you beyond what any web request does (see
[GitHub's privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)).
Turn it off in Quill Settings > Updates. Quill also reads object names from the SQL Servers you connect
to, for completion; that stays on your machine.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- Committers and reviewers: [the repository owner](https://github.com/ianwitherow)
- Approvers: [the repository owner](https://github.com/ianwitherow)
- Privacy: Quill sends nothing anywhere except its update check; see [Privacy](#privacy).

Only the releases built from this repository by the [Release workflow](.github/workflows/release.yml)
are signed. Signing starts once SignPath accepts the project; until then, releases are unsigned.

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
- [docs/RELEASING.md](docs/RELEASING.md) covers releases and code signing.
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) explains how Quill fits together, and
  [docs/ROADMAP.md](docs/ROADMAP.md) lists every feature and its status.

## License

[MIT](LICENSE)

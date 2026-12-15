# Quill SQL for VS Code and Azure Data Studio

T-SQL formatting and completion with Quill: the same engine, settings and profiles as the Quill SSMS
add-in. The extension is a thin LSP client; formatting and completion are done by the bundled .NET
language server (`server/Quill.LanguageServer.dll`, source in `src/Quill.LanguageServer`).

## Requirements

- The .NET 8 runtime or newer (`dotnet --list-runtimes` should show `Microsoft.NETCore.App 8.x` or
  later). If `dotnet` is not on PATH, set `quill.dotnetPath`.
- SQL files must use the `sql` language id, which is what the mssql extension uses.

## Install

From the `.vsix` (built into `artifacts/vscode/`):

```
code --install-extension artifacts/vscode/quill-sql-0.1.0.vsix
```

or Extensions view > `...` > Install from VSIX. Azure Data Studio: File > Install Extension from VSIX
Package. (ADS was retired in February 2026 but still loads plain VS Code extensions; Quill uses only
the `vscode` API.)

### Make Quill the SQL formatter

The mssql extension also registers a SQL formatter, so tell VS Code which one to use. In your user
`settings.json`:

```jsonc
"[sql]": {
  "editor.defaultFormatter": "local.quill-sql"
}
```

To format a statement as soon as you type its `;`, also set `"editor.formatOnType": true` in the
`[sql]` block and `"formatOnSemicolon": true` in Quill's own settings (below). VS Code only sends
on-type requests when `editor.formatOnType` is on; Quill only acts on them when its setting is on.
With `editor.formatOnType` on, Quill also gives keywords, functions and types the profile's case as
you finish them with a space, Enter, `(`, `)` or `,` (`formatWordsWhileTyping`, on by default).

## Commands and keys

| Command | Key | What it does |
| --- | --- | --- |
| Format Document | Shift+Alt+F | Formats every batch that parses. |
| Format Selection | Ctrl+K Ctrl+F | Formats the whole statements the selection touches; a selection that is exactly one piece of a statement (a subquery, a UNION member, a CTE body, a CASE expression, a WHERE clause) formats just that piece. |
| Quill: Format Current Statement | Ctrl+K Ctrl+J | Formats the innermost statement at the caret. Also in the editor context menu. |
| Quill: Settings... | | Windows: opens Quill Settings, a window for every setting with a live preview of the formatter on the selection or the file (`QuillSettings.exe`, bundled; `quill.settingsAppPath` overrides). |
| Quill: Open Settings (settings.json) | | Opens `settings.json`, creating it with defaults if needed. |
| Quill: Open Active Formatting Profile | | Opens `profiles/<active>.json`, or settings.json if the active profile is the built-in one. |
| Quill: Reload Settings | | Reloads settings and the profile now. |
| Quill: Show Log | | The server log (also: click an error in the status bar). |
| Quill: Set Connection for This File | | The server and database completion reads names from (see Completion). Also: click Quill's database item in the status bar. |
| Quill: Expand at Cursor | | `*` to the column list, `alter procedure name` to its definition, `exec name` to its parameters (Tab in SSMS). |
| Quill: Refresh Suggestions | | Forgets the cached database objects and reloads them. |
| Rename Symbol | F2 | On a table alias (where it is declared, or in `c.Column`): renames it and every reference to it in its statement. Subqueries and CTE bodies that declare their own alias with that name keep theirs; a name already used in the query is refused with the reason. |

Ctrl+K Ctrl+J replaces VS Code's Unfold All in SQL editors only.

Results show in the status bar for a few seconds; errors (syntax errors, a broken settings file) stay
there until the next successful format. Syntax errors are also listed in the Quill SQL output channel.

## Completion

The completion list comes from Quill, as in SSMS: tables, views, procedures and functions, columns
(through aliases, CTEs, derived tables, `#temp` and `@table` variables), schemas, databases, variables,
EXEC parameters, built-in functions and keywords, JOIN conditions from foreign keys, and generated
aliases. It ranks items the Quill way (exact, prefix, camel humps such as `soh` for
`SalesOrderHeader`, word start, contains).

- The list opens as you type a word, after `.` (`alias.`, `schema.`), and after a space following
  FROM, JOIN, APPLY, ON, EXEC, UPDATE, INTO, USE and the like. Ctrl+Space opens it anywhere.
- An item with parentheses (a table-valued function, a built-in function) puts the cursor inside them.
- **Tab expansions.** With the cursor right after a `*` in a select list (`select *|`, `c.*|`), right
  after `alter procedure name` (also function, view, trigger), or right after `exec name`, the first item
  of the list is **Expand * to columns**, **Fill in the ALTER definition** or **Insert the parameters**
  (each parameter with its default value, laid out by your profile). Picking a procedure, function, view or
  trigger name after ALTER fills in its definition straight away (Ctrl+Z gives the bare name back).
  **Quill: Expand at Cursor** does the same without the list. Tab itself is left alone; to get the
  SSMS behavior (Tab expands, otherwise indents), add to `keybindings.json`:

  ```jsonc
  {
    "key": "tab",
    "command": "quill.expandAtCursor",
    "args": { "fallbackToTab": true },
    "when": "editorTextFocus && editorLangId == sql && !editorHasSelection && !suggestWidgetVisible && !inSnippetMode && !inlineSuggestionVisible"
  }
  ```

- The mssql extension has its own suggestions. To see only Quill's list, turn them off in your user
  settings: `"mssql.intelliSense.enableSuggestions": false` (the same setting in Azure Data Studio).

### Which database completion uses

Quill needs the file's server and database to list objects. For each SQL file it uses, in order:

1. a connection chosen with **Quill: Set Connection for This File** (Windows authentication; kept per
   file in the workspace);
2. the file's live connection: the mssql extension in VS Code (its exported `getConnectionString`), or
   the editor's connection in Azure Data Studio. Changing the database there is picked up within a
   few seconds;
3. the `quill.connections` setting, e.g. in the workspace's `.vscode/settings.json`:

   ```jsonc
   "quill.connections": [
     { "pattern": "reports/**", "server": "db01", "database": "Reports" },
     { "server": ".", "database": "Shop" }   // every other SQL file
   ]
   ```

A `USE` above the cursor switches the database, as in SSMS. Without a connection the list still has
keywords and the names the script itself declares. The status bar shows the database Quill uses for
the active file and whether its objects are loaded (click it to change the connection).

Objects load in the background on Quill's own small connection pool (application name `Quill`), so a
list never waits: while they load it shows keywords and names from the script and fills in by itself
when they arrive. Quill checks every `completion.metadataRefreshMinutes` minutes whether the schema
changed (a cheap query on `sys.objects`) and reloads only then; **Quill: Refresh Suggestions** reloads
now. Databases in `completion.excludedDatabases` (default `tempdb`) are not loaded.

Passwords: Quill never stores one and never asks for one. Windows authentication is the main case. A
SQL login works only when the mssql extension (or ADS) hands over the connection string at run time;
Quill passes it to its own server process in memory and does not keep it. While
`"quill.trace.server": "verbose"` is set (it would write the message to the log), the password is not
passed and SQL login files get keywords only. Azure AD logins are not supported yet.

Quill's completion options (the same as in SSMS) live in Quill's `settings.json` under `completion`:
`enabled`, `autoListMembers` (the `.`/space triggers; to stop the list while typing words, turn off
VS Code's `editor.quickSuggestions` for `[sql]`), `qualifyColumnsWithAlias`, `includeDefaultSchema`,
`reverseJoinCondition`, `addParenthesesToFunctions`, `bracketing`, `sortByRelevance`,
`camelCaseFiltering`, `aliases`, `excludedDatabases`, `metadataRefreshMinutes`, `detectSchemaChanges`.
VS Code's own list settings (selection, commit characters, Tab/Enter) apply to the list itself.

## VSCodeVim

VSCodeVim's `=` operator runs Format Selection, and Quill widens a range to whole statements, so:

- `==` formats just the current line, laid out and indented as Format Document would (a line that is
  a whole statement formats that statement); a line that is a whole query by itself (say a one-line
  subquery) is formatted alone where it stands;
- `=` over lines that are exactly one piece of a statement (a UNION member, a subquery, a CTE body)
  formats just that piece; over other lines (`=ap`, `=G`, a visual selection) it formats just those
  lines, or the statements when the lines are whole statements;
- `gg=G` formats the whole document.

A statement formatted this way comes out exactly as Format Document would produce it. This needs
Quill to be the default SQL formatter (above).

If VSCodeVim swallows Ctrl+K before the Ctrl+K Ctrl+J chord can start, add
`"vim.handleKeys": { "<C-k>": false }`.

## Settings

Quill's formatting settings are not VS Code settings. They live in one folder shared with the SSMS
add-in and the CLI:

```
%APPDATA%\Quill\settings.json           formatting switches, environments, warnings, ...
%APPDATA%\Quill\profiles\<name>.json    formatting profiles; settings.formatting.activeProfile picks one
```

The `QUILL_HOME` environment variable overrides the folder (on Linux and macOS the default is
`~/.config/quill`). Comments and trailing commas are allowed. The server watches the folder and
reloads on save; if the file does not parse, the previous settings stay in effect and the error is
shown in the status bar.

VS Code settings:

| Setting | Default | |
| --- | --- | --- |
| `quill.settingsDirectory` | `""` | Use another settings folder. `~` and `%VARS%` are expanded. |
| `quill.serverPath` | `""` | A different `Quill.LanguageServer.dll` (run with dotnet) or server executable. Empty: the bundled server. |
| `quill.dotnetPath` | `"dotnet"` | The dotnet executable that runs the server. |
| `quill.connections` | `[]` | Completion connections for files without an mssql/ADS connection (see Completion). |

Changing any of the first three restarts the server.

## WSL

In a WSL window (Remote - WSL), VS Code runs the extension, and so the server, inside Linux:

- install .NET 8 or newer in the distro (`dotnet` on PATH there, or set `quill.dotnetPath`);
- point Quill at the Windows settings folder so it shares settings with SSMS: either
  `export QUILL_HOME=/mnt/c/Users/<you>/AppData/Roaming/Quill` in the environment VS Code's server
  starts with (for example `~/.profile`), or set `quill.settingsDirectory` to that path in the WSL
  remote settings;
- file-change events from Windows do not reach Linux watchers, so after editing the settings from
  Windows run **Quill: Reload Settings**;
- completion connects from Linux, where Windows authentication is not available; use the Windows-side
  setup below for completion against SQL Server with Windows logins.

Alternatively, keep Quill on the Windows side even in WSL windows (Windows dotnet, `%APPDATA%\Quill`
as usual) with `"remote.extensionKind": { "local.quill-sql": ["ui"] }` in your user settings. (Not
tested yet.)

## Building

From `hosts/vscode`:

```
npm install
npm run build          # type-check and bundle src/ into dist/extension.js
npm run build:server   # dotnet publish the language server into server/
npm run package        # build:server + build, then the .vsix into artifacts/vscode/
npm run test:smoke     # protocol smoke test against server/ (see test/smoke.mjs)
```

The smoke test can also run completion against a real database (read-only metadata queries; it
prints counts and timings, never object names):
`node test/smoke.mjs --sql-server . --sql-database <db>`.

`npm run watch` rebuilds the extension on change. Under WSL with only the Windows .NET SDK, run the
smoke test with `node test/smoke.mjs --dotnet "/mnt/c/Program Files/dotnet/dotnet.exe"`.

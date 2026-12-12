# Quill SQL for VS Code and Azure Data Studio

T-SQL formatting with Quill profiles: the same engine, settings and profiles as the Quill SSMS
add-in. The extension is a thin LSP client; formatting is done by the bundled .NET language server
(`server/Quill.LanguageServer.dll`, source in `src/Quill.LanguageServer`).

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
| Format Selection | Ctrl+K Ctrl+F | Formats the whole statements the selection touches. |
| Quill: Format Current Statement | Ctrl+K Ctrl+J | Formats the innermost statement at the caret. Also in the editor context menu. |
| Quill: Open Settings | | Opens `settings.json`, creating it with defaults if needed. |
| Quill: Open Active Formatting Profile | | Opens `profiles/<active>.json`, or settings.json if the active profile is the built-in one. |
| Quill: Reload Settings | | Reloads settings and the profile now. |
| Quill: Show Log | | The server log (also: click an error in the status bar). |

Ctrl+K Ctrl+J replaces VS Code's Unfold All in SQL editors only.

Results show in the status bar for a few seconds; errors (syntax errors, a broken settings file) stay
there until the next successful format. Syntax errors are also listed in the Quill SQL output channel.

## VSCodeVim

VSCodeVim's `=` operator runs Format Selection, and Quill widens a range to whole statements, so:

- `==` formats the statement on the current line (inside a procedure: just that statement, indented
  for its context);
- `=ap`, `=G`, or `=` over a visual selection formats every statement the lines touch;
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

Changing any of them restarts the server.

## WSL

In a WSL window (Remote - WSL), VS Code runs the extension, and so the server, inside Linux:

- install .NET 8 or newer in the distro (`dotnet` on PATH there, or set `quill.dotnetPath`);
- point Quill at the Windows settings folder so it shares settings with SSMS: either
  `export QUILL_HOME=/mnt/c/Users/<you>/AppData/Roaming/Quill` in the environment VS Code's server
  starts with (for example `~/.profile`), or set `quill.settingsDirectory` to that path in the WSL
  remote settings;
- file-change events from Windows do not reach Linux watchers, so after editing the settings from
  Windows run **Quill: Reload Settings**.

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

`npm run watch` rebuilds the extension on change. Under WSL with only the Windows .NET SDK, run the
smoke test with `node test/smoke.mjs --dotnet "/mnt/c/Program Files/dotnet/dotnet.exe"`.

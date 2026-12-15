# Quill for SSMS

T-SQL formatting inside SQL Server Management Studio, driven by `Quill.Core`. One build loads in:

| SSMS     | Shell                         | Bitness | Manifest used                          |
|----------|-------------------------------|---------|----------------------------------------|
| 17       | VS 2015 isolated shell        | 32-bit  | `extension.vsixmanifest` (2010 schema) |
| 18/19/20 | VS 2017 isolated shell        | 32-bit  | `extension.vsixmanifest` (2010 schema) |
| 21/22    | VS 2022 / VS 2026 shell       | 64-bit  | `ssms21.vsixmanifest.xml` (2011 schema), copied in as `extension.vsixmanifest` by `install.ps1` |

## How it works

- **Editor hook (MEF).** `QuillTextViewListener` is an `IVsTextViewCreationListener` for every editable
  text view. For views it recognises as SQL it inserts `SqlCommandFilter` into the view's command chain.
  This part loads with the editor, without the package.
- **SQL detection** (`SqlViewDetector`) is deliberately permissive: the content type is (or derives from)
  `SQL`, `SQL Server Tools`, `T-SQL90` and friends; or the file is `*.sql`; or the view has no file (a new
  query window) and its content type is not obviously something else (XML, plan, output, MDX/DAX, ...).
  Every distinct decision is written to the log with the content type chain, so a missed editor is easy
  to diagnose.
- **Command filter.** In SQL editors it handles the standard commands:
  - `Edit.FormatDocument` (VSStd2K 143) -> `FormatDocument`
  - `Edit.FormatSelection` (VSStd2K 112) -> `FormatRange` over the selection; an empty selection means
    the statement at the caret
  - typing `;` with `formatOnSemicolon` -> lets the `;` through, then `FormatCompletedStatement`
  - Paste with `formatOnPaste` -> lets the paste through, then formats the pasted range

  - Tab while the alias rename hint shows (`completion.aliasRenameHint`): after you type over a table
    alias where it is declared (`from Customer c` to `cu`), "Tab: rename c to cu (n references)" appears
    next to it, and Tab renames the references in its statement (one undo step, "Quill rename alias").
    Subqueries and CTE bodies that declare their own alias with that name keep theirs; a name that is
    already used in the query is refused with a note instead. Esc, moving the caret out of the name,
    editing anywhere else or typing a space after it ends the offer. The completion list, snippet
    placeholders and `*` expansion still have Tab first.

  The result is one buffer edit in a single undo step ("Quill: Format"); the caret (and selection) is
  moved with `FormatResult.MapOffset` so it stays on the same token. The result message goes to the
  status bar; syntax errors go to the **Quill** pane of the Output window (when `reportSyntaxErrors`
  is on). Anything else is passed down the chain untouched, and nothing in the filter ever throws into SSMS.
- **Package and menus.** `QuillPackage` implements `IVsPackage`/`IOleCommandTarget` directly (no MPF,
  whose assembly names change with every VS version). It is registered by `Quill.Ssms.pkgdef` and owns the
  commands in `Quill.vsct`. It is **not auto-loaded** (VS 2022-based SSMS blocks synchronous auto-load);
  the shell loads it the first time a Quill command runs.
- **Settings** come from `%APPDATA%\Quill` (or `QUILL_HOME`): `settings.json` and `profiles\<name>.json`,
  shared with every other Quill host. The files are watched; saving them rebuilds the engine immediately.
  Settings errors are shown in the status bar and the Quill output pane, and the previous good engine
  (or the defaults) keeps working.
- **Compatibility tricks.** Compiled against the v14 (VS 2015) editor assemblies, which SSMS 18+ redirect
  to their own versions; the 7.1 COM interop assemblies are found in the GAC (SSMS 17), `PublicAssemblies`
  (SSMS 18-20) or redirected to the 17.0 facades (VS 2022 shells). ComponentModelHost and the MPF shell
  assemblies are avoided on purpose (SSMS 19 ships them at versions it does not redirect).
  SSMS ships its own, older ScriptDom (SSMS 19: 16.0 in `Extensions\Application`); Quill's ScriptDom (18.0)
  and `Quill.Core` are loaded from the extension folder through a pkgdef `BindingPaths` entry plus an
  `AssemblyResolve` fallback.

## Commands and keys

| Command | Where | Default key (Text Editor scope) |
|---|---|---|
| Format Document (`Edit.FormatDocument`) | Tools > Quill, SQL editor context menu > Quill | Ctrl+K, Ctrl+D |
| Format Selection (`Edit.FormatSelection`) | Tools > Quill, SQL editor context menu > Quill | Ctrl+K, Ctrl+F |
| Format Current Statement (`Quill.FormatCurrentStatement`) | Tools > Quill, context menu | Ctrl+K, Ctrl+J |
| Settings... (`Quill.Settings`) - Quill Settings, a window for every setting, with a live preview of the formatter on the selection or the query | Tools > Quill | - |
| Open Settings File (`Quill.OpenSettings`) - `settings.json` in the editor | Tools > Quill | - |
| Open Active Profile (`Quill.OpenActiveProfile`) - creates `profiles\<active>.json` from the built-in profile if it does not exist | Tools > Quill | - |
| Reload Settings (`Quill.ReloadSettings`) | Tools > Quill | - |

The context-menu placement uses the SQL query editor's context menu id as reported by the SSMS
extension community (`{33F13AC3-80BB-4ECB-85BC-225435603A5E}:0x50`); if it does not show there, Tools >
Quill and the shortcuts still work. The menu's Format Document / Format Selection simply run the standard `Edit.*` commands on the active
editor, so they behave exactly like the shortcuts. Rebind anything in Tools > Options > Environment >
Keyboard (search for `Quill.` or `Edit.Format`).

### ViEmu

ViEmu's `=` operator selects the motion's lines and executes `Edit.FormatSelection`, which SSMS normally
leaves unhandled. Quill handles it, so:

- `==` formats just the line under the cursor (with the default `rangeMode: "Statement"`), laid out and
  indented as Format Document would; a line that is a whole query by itself (a one-line subquery or UNION
  member) is formatted alone where it stands
- visual `=` (or Format Selection) over exactly one piece of a statement (a UNION member, a subquery, a
  CTE body, a CASE expression, a WHERE clause) formats just that piece
- `=ip`, `=G`, visual `=` otherwise format just the lines the motion touches, or the statements when
  those lines are whole statements; `rangeMode: "WholeStatements"` makes every range format whole statements
- `gg=G` is Format Document

Format-on-semicolon only fires when typing `;` actually inserted text, so `;` as a ViEmu motion in normal
mode is ignored.

### VsVim surround (SSMS 21 and 22)

With VsVim installed, Quill adds vim-surround's commands (Settings > Vim > Surround, `vim.surround`):

- `ys{motion}{char}`: motions `w W e E $`, text objects `iw aw iW aW`, `i" a" i' a'` (and the backtick
  pair), `i( a( ib ab`, `i[ a[`, `i{ a{ iB aB`, `i< a<`; `yss{char}` takes the line without its indent
- `ds{char}` deletes the surrounding pair, `cs{old}{new}` changes it; `S{char}` surrounds a visual
  selection (in visual line mode the characters go on lines of their own and the lines are indented)
- `( [ { <` put a space inside, `) ] } >` and `b B r a` do not; `ds(` and `cs(` also take that space away;
  any other punctuation surrounds with itself (`ysiw*`)
- quotes pair on the cursor's line, reading SQL's doubled quote (`'it''s'`) as one string; brackets pair
  across lines and skip the ones inside strings and comments

`.` does not repeat a surround (VsVim's repeat only knows its own commands). A count or a register before
`y`, `d` or `c` leaves the keys to VsVim. Without VsVim (SSMS 17-20 with ViEmu) nothing changes.

## Build

Windows only (the VS SDK command-table compiler, `vsct.exe`, comes from the `Microsoft.VSSDK.BuildTools`
package). Either of these, from the repository root:

```
dotnet build src\Quill.Ssms\Quill.Ssms.csproj -c Release
MSBuild.exe src\Quill.Ssms\Quill.Ssms.csproj -restore -p:Configuration=Release
```

The ready-to-copy extension folder is written to `artifacts\ssms\Quill`:

```
Quill.Ssms.dll                                  package + MEF part, menus embedded as Menus.ctmenu
Quill.Ssms.pdb
Quill.Core.dll
Microsoft.SqlServer.TransactSql.ScriptDom.dll
Quill.Ssms.pkgdef                               UTF-16 LE, CRLF
extension.vsixmanifest                          SSMS 17-20
ssms21.vsixmanifest.xml                         SSMS 21+ (renamed by install.ps1)
```

The menu resource version in the pkgdef is derived from the last-write time of `Quill.vsct`, so SSMS
re-merges the menus whenever the command table changes. No `.vsix` is produced: SSMS 17-20 have no
VSIX installer for third-party extensions, so installation is a folder copy.

## Install and uninstall

Close every SSMS window, then from an **elevated** PowerShell in the repository root:

```
powershell -ExecutionPolicy Bypass -File src\Quill.Ssms\install.ps1              # every SSMS found
powershell -ExecutionPolicy Bypass -File src\Quill.Ssms\install.ps1 -Version 19  # only SSMS 19 (17,19 also works)
powershell -ExecutionPolicy Bypass -File src\Quill.Ssms\install.ps1 -Uninstall
powershell -ExecutionPolicy Bypass -File src\Quill.Ssms\install.ps1 -List       # show what it finds (no admin needed)
```

For each target the script:

1. finds the SSMS IDE folder (SSMS 17: `C:\Program Files (x86)\Microsoft SQL Server\140\Tools\Binn\ManagementStudio`;
   18-20: `C:\Program Files (x86)\Microsoft SQL Server Management Studio NN\Common7\IDE`; 21+: `vswhere -products * -prerelease`
   plus `C:\Program Files\Microsoft SQL Server Management Studio NN\<channel>\Common7\IDE`),
2. replaces `<IDE>\Extensions\Quill` with the build output and the right manifest for that version,
3. touches `<IDE>\Extensions\extensions.configurationchanged`, which makes SSMS rebuild its merged
   package/menu configuration and MEF cache on the next start,
4. deletes the current user's `ComponentModelCache` for that SSMS version (a cache; SSMS rebuilds it).

It refuses to run without elevation or while `Ssms.exe` is running. Uninstall removes the folder and
does the same refresh; your settings in `%APPDATA%\Quill` are left alone. Steps 3 and 4 use the account
that runs the elevated prompt, so run it from your own account (UAC), not a separate admin login.

**Does SSMS 17 need `Ssms.exe /setup`?** It should not: like later versions it scans the `Extensions`
folder for pkgdefs at startup (`PkgDefSearchPath` in `ssms.pkgdef` includes it), and the touched
`extensions.configurationchanged` forces the rebuild. If Tools > Quill is still missing after a restart,
run the script again with `-RunSetup`, which runs `Ssms.exe /setup` for each target (waits up to two
minutes) to force the menu merge.

SSMS 21/22: Microsoft says third-party extensions are not supported (they are not blocked). The SSMS 21+
manifest targets `Microsoft.VisualStudio.Ssms` `[21.0,)` on amd64 and arm64.

## Conflicts: SQL Complete

Uninstall Devart SQL Complete, or at least unbind its formatter. It binds its own commands to the same
shortcuts and has its own format-on-type, and both extensions would compete for the same keystrokes. In
Tools > Options > Environment > Keyboard, check that `Edit.FormatDocument` and `Edit.FormatSelection`
are on Ctrl+K, Ctrl+D / Ctrl+K, Ctrl+F in the Text Editor scope and that no SQL Complete command shares them.

## Troubleshooting

- **Log:** `%APPDATA%\Quill\logs\ssms.log` (rolls to `ssms.log.1` past 512 KB). It records the SSMS
  version and bitness, every editor-detection decision (content type chain, roles, file), each format
  (timing, result) and every error.
- **Output window, Quill pane:** settings errors and syntax errors (with line and column).
- **Nothing happens on Ctrl+K, Ctrl+D:** look in the log for the `View (...)` line of that editor.
  `-> not SQL` means the content type was not recognised; the logged content type name is what
  `SqlViewDetector` needs to accept. No `View` lines at all means the MEF part did not load (next point).
- **MEF part not loaded:** check
  `%LOCALAPPDATA%\Microsoft\SQL Server Management Studio\<version>\ComponentModelCache\Microsoft.VisualStudio.Default.err`
  (`<version>` is `14.0` for SSMS 17, `19.0_IsoShell` for SSMS 19), and the ActivityLog: start
  `Ssms.exe /log`, then read `%APPDATA%\Microsoft\SQL Server Management Studio\<version>\ActivityLog.xml`
  and search for `Quill`.
- **No Tools > Quill menu:** reinstall with `-RunSetup`. The package itself only loads when a Quill
  command runs, so `QuillPackage loaded` appears in the log only after first use.
- **Stale behaviour after an upgrade:** close SSMS and run `install.ps1` again (it clears the MEF cache).

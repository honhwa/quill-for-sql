# Quill architecture

Quill is a T-SQL formatter and IntelliSense for SSMS, VS Code and Azure Data Studio: the formatter
(driven by a profile), statement-aware formatting for vim's `=`, completion, snippets, parameter info,
execution warnings, environment tab colors, history, notifications and the rest of the features listed
in `docs/ROADMAP.md`.

## Layout

```
src/Quill.Core            netstandard2.0. All logic. Depends on ScriptDom only.
src/Quill.Cli             net8.0 console: quill format | check | complete | signature | occurrences | crud |
                          import-devart | import-snippets | import-history
src/Shared                source files compiled into more than one project (the SQL Complete history reader)
src/Quill.LanguageServer  net8.0 LSP server over stdio, used by VS Code (and ADS)
src/Quill.Ssms            net472 VSIX for SSMS 17 through 20
src/Quill.Ssms21          the same source built against the VS 2022 SDK, for SSMS 21 and 22
src/Quill.Settings        net472 WPF settings window (QuillSettings.exe), shipped in the SSMS extension folder
src/Quill.Setup           net472 WinForms installer (artifacts\Quill-Setup.exe) with the SSMS and VS Code packages embedded
hosts/vscode              VS Code / Azure Data Studio extension (TypeScript LSP client)
tests/Quill.Core.Tests    golden-file tests for the formatter
```

Every host is a thin adapter: it gets text from its editor, calls `QuillEngine`, and applies the
`TextEdit` it gets back. Nothing host-specific lives in Core, and nothing formatting-specific lives in
a host.

## Core API (`Quill.Core`)

```csharp
var engine = QuillEngine.Load(new SettingsStore());     // settings.json + active profile
FormatResult r = engine.FormatDocument(text);           // Ctrl+K,Ctrl+D, vim gg=G
FormatResult r = engine.FormatRange(text, start, len);  // Ctrl+K,Ctrl+F, vim = / == / =ap
FormatResult r = engine.FormatStatementAt(text, caret); // Ctrl+K,Ctrl+J
FormatResult r = engine.FormatCompletedStatement(text, semicolonOffset); // format on ';'
TextSpan? s    = engine.FindStatementAt(text, caret);
engine.CheckExecution(sql, server, database)            // UPDATE/DELETE without WHERE, TRUNCATE, DROP
engine.ResolveEnvironment(server, database)             // Production/Sandbox/... + color
CompletionList l = engine.Complete(text, caret, metadata);    // items + the span they replace
ExpansionEdit e  = engine.ExpandAtCaret(text, caret, metadata); // Tab: * -> columns, alter proc x -> definition
SnippetExpansion x = engine.ExpandSnippet(text, start, length, snippet);  // body, caret, placeholders
SignatureHelpResult h = engine.SignatureAt(text, caret, metadata);        // parameter info
IReadOnlyList<TextSpan> o = engine.OccurrencesAt(text, caret, metadata);  // highlight references
AliasRename a = engine.AliasAt(text, caret);            // a table alias and its references (rename)
AliasRenameResult r = a.RenameTo("cu");                 // checked edits, or why not (taken, malformed)
engine.FindOpenTransactions(sql)                        // BEGIN TRAN left open (reminder)
engine.TabCaption(values) / MainWindowCaption(values)   // caption templates
CrudResult c = engine.GenerateCrud(table, database);    // CRUD procedures, formatted
```

Other Core areas: `Quill.Core.History` (`HistoryStore`: JSON lines per month under
`<settings>/history`, query, delete, retention, import), `Quill.Core.Results` (grid aggregates and the
CSV writer), `Quill.Core.Crud`, `Quill.Core.Analysis` (execution warnings, environments, captions, open
transactions).

### Completion (`Quill.Core.Completion`)

- `MetadataLoader` reads a database in one round trip through any `DbConnection` (objects, columns,
  parameters, keys, foreign keys, synonyms, table types, users and roles) into a `DatabaseModel`. Hosts
  implement `ICompletionMetadata` (current database, other databases on demand, definitions) and own caching.
- `SqlContext` analyses the text around the caret from lexer tokens only, so half-typed SQL works:
  batch, enclosing subquery, statement (with continuation rules such as `insert ... select`), the
  query specification between UNION/EXCEPT, its row sources and aliases, CTEs, derived tables,
  `@table` variables, `#temp` tables (CREATE TABLE and SELECT INTO), and the clause at the caret.
  Besides queries and DML it knows the statements that name existing things: GRANT / DENY / REVOKE
  (permission names, the securable, users and roles), DROP, ALTER TABLE / INDEX / SCHEMA / ROLE / USER /
  AUTHORIZATION, CREATE INDEX / TRIGGER / SYNONYM / SCHEMA, ENABLE / DISABLE TRIGGER, UPDATE STATISTICS
  and BACKUP / RESTORE. Inside a string literal it lists names only where the string is an argument
  that names an object or principal (OBJECT_ID, COL_LENGTH, sp_help and similar, sp_rename, DBCC
  CHECKIDENT, EXECUTE AS USER, sp_addrolemember); every other string stays silent. A caret in the
  whitespace after a word a statement cannot end with (`from`, `on`, `to`, `exec`, ...) stays in that
  statement, even with the next statement right below.
- `CompletionEngine` turns that into items; `CompletionMatcher` filters and ranks them as the user
  types (exact, prefix, camel humps such as `soh`, word start, contains).
- Tab expansions (`CompletionEngine.TryExpand`, `ExpansionAt` for hints without fetching anything): `*`
  to the column list, `alter procedure name` to the stored definition, and `exec proc` to its
  parameters. Parameter defaults are not in sys.parameters for T-SQL procedures, so `ProcedureDefaults`
  parses the header of the stored definition (up to the body's AS) with ScriptDom. Column and parameter
  lists are laid out by formatting the statement with the profile, or stacked by hand when it does not
  parse yet.
- `quill complete file.sql --server . --database Db` prints the list at a `|` marker, for testing.

`FormatResult`: `Success`, `Edit` (one minimal `TextEdit {Start, Length, NewText}` or null when the
text is already formatted), `Diagnostics` (syntax errors, 1-based line/column), `Message` (one line
for a status bar), `MapOffset(int)` (keeps the caret on the same token after the edit).

`QuillEngine` is immutable and thread-safe. When settings change, build a new one and swap it.

### Range formatting semantics (the vim `=` contract)

A range is widened to whole statements, unless it is exactly one unit inside a statement:

- the range (trimmed of whitespace, and of comments at its edges) is exactly one syntactic unit inside
  a statement: only that unit is formatted and the rest of the statement stays byte for byte. A unit is
  a fragment of the parsed statement whose first and last tokens are the range's: a query (a UNION
  member, a subquery or derived table body, a CTE body), a CASE expression, a search condition, a
  clause (FROM, WHERE, GROUP BY, HAVING, ORDER BY), a join or table reference, a scalar expression, or
  a whole select list. Text that would parse on its own but is no node of the statement does not count
  (`b = 1 or c = 2` out of `a = 1 and b = 1 or c = 2`), nor does the left part of a chain of the same
  operator (`A union all B` out of `A union all B union all C`, `x and y` out of `x and y and z`);
- a single whole line (vim's `==`) only counts as a unit when it is a query, subquery, CASE expression
  or CTE by itself;
- any other range inside statements (`==` on `from ...`, a UNION member with the `union all` after it):
  only the lines it touches are formatted. Their code, from the first token on those lines to the last,
  is cut out of the formatted batch (`FormatLines`), so each line reads as it would after Format
  Document and the lines around it stay as they were; skipped when a token runs past those lines or a
  comment in them would not come out the same;
- lines that are exactly whole statements (at any depth, so statements inside a procedure too) format
  those statements, as does a range in a statement written on one line;
- no selection (Format Current Statement): the innermost statement at the caret;
- `gg=G` selects everything, which is the same as Format Document.

The batch is always formatted as a whole and only the target statements (or the unit) are spliced
back, so a statement formatted with `==` comes out exactly as Format Document would produce it. A unit's
text is taken from the formatted batch the same way; its lines after the first keep their indentation
relative to the unit's first line, measured from the column the unit starts at, so it stays where it
was. `formatting.rangeMode: "WholeStatements"` turns units and lines off (every range formats whole
statements).

## Settings

One directory shared by all hosts: `%APPDATA%\Quill` (override with `QUILL_HOME`).

```
settings.json          QuillSettings: formatting switches, environments, warnings, ...
profiles/<name>.json   FormatProfile, selected by settings.formatting.activeProfile
snippets.json          snippets (written by the Snippets page of Quill Settings; the built-in set while missing)
history/               execution history, one JSON-lines file per month
logs/                  ssms.log, setup.log
```

JSON allows comments and trailing commas. `SettingsStore.EnableWatching()` raises `Changed` when
any of these files change; hosts reload the engine on that event.

Quill Settings (below) edits all three files; hand edits keep working.

Core deliberately has no JSON library dependency (`Quill.Core.Json`): SSMS loads its own copies of
System.Text.Json and Newtonsoft.Json and a second version in-process fails to bind.

## Formatter design

1. Split the document into batches on `GO` (and SQLCMD `:` lines) using the lexer.
2. Parse each batch with ScriptDom. A batch with syntax errors is left untouched and reported.
3. Walk the AST with a token cursor. Every original token, comments included, is emitted exactly
   once and in order; the AST only decides the whitespace between tokens. Node types without a
   dedicated layout fall back to "tokens with normal spacing", so unknown syntax is never lost.
4. Layout is a small document IR (text, soft/hard line breaks, indent, groups with "single line"
   policies, fill for wrapped lists, tables for aligned columns) rendered against the right margin.
5. Safety net: the output is re-lexed and its tokens compared with the input (ignoring whitespace
   and case where case does not matter). Any difference aborts that batch and leaves it untouched.

## Quill Settings (`src/Quill.Settings`)

`QuillSettings.exe`: one window for every setting, so nobody has to edit the JSON by hand.

- Opened by Quill > Settings... in SSMS (`Features/SettingsWindow.cs`, cmdid 0x0208) and Quill: Settings...
  in VS Code (`settingsWindow.ts`; the VSIX bundles the app in `server/settings`, `quill.settingsAppPath`
  overrides). Both pass the editor's selection, or the whole query, as a temp file (`--sample`, deleted once
  read), plus `--page`, `--theme dark|light`, `--font`, `--font-size` and `--settings-dir`. One window at a
  time: a second start hands its page, SQL and connections to the open one (WM_COPYDATA) and exits.
- My Servers says which environment each server is in, and Environments what that looks like (color, badge,
  warnings): a badge only comes from its environment. The settings window moves what older files keep
  elsewhere and saves the move after a backup (`MoveOlderSettings`): `environmentRules` into My Servers
  (`EnvironmentResolver.MoveRules`; the rows go before the first row with an environment, so every
  connection keeps its own) and `caption.tabBadge` into each environment without a badge (`MoveTabBadge`).
  It never shows those two. Until then the hosts read them where they were.
- Server and Database cells of the tables (My Servers) offer values as you type
  (`Ui/SuggestBox.cs`, `Model/KnownServers.cs`), each labeled with where it came from: what SSMS is connected
  to now (open query windows and Object Explorer's servers, passed as `--connections`, a temp file of
  "server TAB database" lines deleted once read), the servers in SSMS's Connect dialog history (each
  version's `UserSettings.xml` under %APPDATA%\Microsoft\SQL Server Management Studio; only its Instance and
  Database elements are read, never the user name or password), and the servers and databases other rows
  name. Databases follow the row's server ("." / "(local)" / "localhost" / this machine count as one).
- Pages come from Quill.Core's models by reflection (`Model/OptionCatalog.cs`): every `FormatProfile` option
  and every `QuillSettings` section, so a new setting shows up without UI work. Labels and descriptions:
  Quill.Core's XML doc comments (`GenerateDocumentationFile`, embedded in the exe), overridden or filled in by
  `OptionText` (formatter) and `SettingsText` (settings.json: page order, labels, fixed value lists, ranges).
  The editor follows the type: switch, list (enums, and strings or numbers with a fixed set), number, text,
  color, comma-separated list, table (a `List<T>` of objects: add, remove, reorder, a cell per property),
  multi-line template. Search covers every page; snippets have their own page.
- Saving writes only what changed into the file as it is on disk now (`Model/JsonTextEditor.cs` edits the
  text by spans), so comments, key order and keys Quill does not know stay, including unknown keys on the
  rows of a table and on snippets. No file yet: a profile is written whole, settings.json gets only the
  changed keys. The hosts reload on the file change, as for hand edits.
- The formatter page previews `QuillEngine.FormatDocument` on every change, colored with ScriptDom's token
  stream: the lines the last edit changed are marked, and the lines the selected option affects (the text
  formatted with that option's other values, diffed). Built-in samples use an invented plant-nursery schema;
  "Follow selection" picks the sample the selected option changes.
- The profile bar (which profile is open, whether the hosts use it, and a button to make them) sits above
  every Formatting page, Match my style included.
- Match my style (`Ui/MatchStylePage.xaml`, `Model/StyleMatch.cs`), first under Formatting and linked from the
  top of the formatter page, walks through three steps (paste, find, save): the user pastes SQL laid out their
  way and `Quill.Core.Formatting.StyleLearner` finds the profile that lays it out the same, starting from the
  profile open in the bar. A paste starts the search; opening another profile searches again from it.
  The formatter changes only white space and case, so the sample and any layout of it have the same tokens;
  comparing them gap by gap (line break, blank line, indent, spaces) and word by word (case) scores a profile.
  Tabs and the indent size are read from the lines; the other settings are searched (coordinate descent,
  then pairs within a clause, then the "same as SELECT" switches), with ties keeping the starting profile's
  value so nothing changes without evidence. The page lists each change with the statements for and against
  it (mixed samples), marks the lines no setting reproduces, names the kinds of statement the sample lacks,
  and saves the result as a new profile (made the one in use unless unticked) or into the starting one. A run in the background, cancellable;
  about 0.5 s for 70 lines, 2.6 s for 1,000.
- `--screenshot file.png` renders the window offscreen (no window shown) for checking the layout
  (`--match sample.sql` fills and runs Match my style, `--match-view layout` shows the result).
- The Vim page is only listed when VsVim is installed in an SSMS 21 or later for this account
  (`Model/VsVim`), and never in a screenshot, so the docs show what someone new sees. Setup likewise offers
  Vim keys only when it carries VsVim or finds it installed.
- `Model/` is WPF-free and compiled into `tests/Quill.Core.Tests` too (`SettingsWindowTests`).

## Hosts

### SSMS (src/Quill.Ssms)

- One AnyCPU net472 assembly for SSMS 17 (VS 2015 shell) through SSMS 20, compiled against the v14
  editor assemblies (SSMS 18+ redirect them to their own versions) and the 7.1 COM interop assemblies.
- SSMS 21 (VS 2022 shell) and SSMS 22 (VS 2026 shell), both 64-bit, have no redirect from the 7.1 interop
  assemblies (and their types differ from the 17.0/18.0 ones), so `src/Quill.Ssms21` compiles the same
  source against the 17.0 editor assemblies and the consolidated `Microsoft.VisualStudio.Interop`, which
  SSMS 22 redirects to 18.0. Same assembly name and pkgdef; laid out in `artifacts\ssms21\Quill`.
  It does not use the MPF `Microsoft.VisualStudio.Shell.xx.0` assemblies, whose names change per VS
  version: the package implements `IVsPackage`/`IOleCommandTarget` directly.
- A text-view command filter handles the standard `Edit.FormatDocument` and `Edit.FormatSelection`
  commands in SQL editors. This is what makes ViEmu work: ViEmu's `=` operator selects the lines and
  executes `Edit.FormatSelection`, which SSMS normally leaves unhandled.
- Custom commands (Format Current Statement, settings, Refresh Suggestions) come from a .vsct menu.
  Refresh Suggestions and SSMS's Refresh Local Cache (Ctrl+Shift+R) run each other (`LocalCacheLink`, through
  DTE), so Quill's suggestions and SSMS's IntelliSense reload together.
- Completion uses the editor's legacy `ICompletionBroker` (present in every SSMS shell) with Quill's own
  `CompletionSet`; the command filter drives it (typing, Tab, Enter, Esc, arrows, Ctrl+Space, Ctrl+J).
  The window's connection is read by reflection from SSMS's `ServiceCache.ScriptFactory`, the current
  database from the window caption (or a USE in the script); metadata loads on Quill's own pooled
  connections in the background. SSMS's own "Auto list members" and "Parameter information" (Text
  Editor > Transact-SQL > General) are switched off by `Features/SsmsListsOff` the first time Quill runs
  in an SSMS install (`IVsTextManager.SetUserPreferences` for the SQL buffer's language service; once
  per install, recorded in `ssms-lists-turned-off.txt`; `completion.turnOffSsmsLists` = false skips it). Ctrl+Space always opens the list (it never
  commits a single match). Tables, views and modules get a WPF tooltip (`ObjectToolTip`, an
  `IUIElementProvider<Completion, ICompletionSession>`) with every column, key and index marks and the
  estimated row count; VS Code gets the same as a Markdown table. `StarExpansionHint` shows "Press Tab
  to expand columns" in its own adornment layer when the caret rests after an expandable `*` ("to bring
  in the definition" after an ALTER target, "to insert the parameters" after an EXEC procedure name).
  Committing a procedure from the list after EXEC inserts only its name; Tab again expands.
  `Features/Refactor/AliasRenameHint` watches edits: when the first change of a burst is inside an alias
  declaration (`engine.AliasDeclarationAt` on the snapshot before it) and, after a pause, the text is still
  that snapshot with only the declaration changed, it asks `AliasRename.RenameTo` and shows "Tab: rename c
  to cu (n references)" (or why the name is taken) in the same adornment layer. Tab, taken only while the
  hint shows and after completion has passed on it, maps the reference spans from the old snapshot to the
  current one and replaces them in one undo unit. The language server serves the same rename as
  textDocument/prepareRename and textDocument/rename (`Handlers/RenameHandlers`).
  `CompletionHoverPreview` shows the same tooltip for an item the mouse rests on
  (`completion.hoverPreviewDelayMs`, default 400, 0 = off) without selecting it. It watches the mouse on
  the presenter's `SurfaceElement` (`IPopupIntellisensePresenter`). It maps the `ListBoxItem` to its
  `Completion` through the presenter's internal `CompletionView.Completion`, the same in the SSMS 19 and 22
  shells. It shows a WPF `Popup` beside the list.
  `ObjectHover` gives the same panel as Quick Info for the object name the mouse rests on
  (`completion.hoverDetails`): an `IAsyncQuickInfoSource` in the SSMS 21/22 build (those shells ignore
  legacy sources) and an `IQuickInfoSource` in the SSMS 17-20 one. The name comes from
  `CrudTarget.NameAt` on the hovered line, the object from the window's metadata. SSMS's own one-line
  tooltip is its MPF language service answering `GetDataTipText`, which it does only while
  `Preferences.EnableQuickInfo` is true; `SsmsTipGate` sets that flag false (in memory) while the mouse is
  on an object's name and back as soon as it leaves, so columns and variables keep SSMS's tooltip. The
  panel's copy button (also in the list's tooltip) puts `QuillEngine.ColumnDefinitions` on the clipboard.
- Editor features hang off the MEF text view listener: `Features/FeatureHub` starts global features once
  and attaches per-view ones. Global features start with SSMS (`QuillStartup`, once the shell is idle):
  SSMS 17-20 auto-load `QuillPackage` (Autoload.Ssms17.pkgdef, synchronous, which those shells allow);
  SSMS 21+ block synchronous auto-load, so the Ssms21 build adds `QuillLoader`, a small MPF
  `AsyncPackage` that loads in the background (Autoload.Ssms21.pkgdef, the only MPF use, so the SSMS
  17-20 build stays free of version-specific MPF assemblies). The first SQL editor still starts them
  if neither ran. The build appends the right Autoload pkgdef to Quill.Ssms.pkgdef. Per-view command
  hooks implement `IViewCommandHandler` and are chained after
  completion in `SqlCommandFilter` (snippets first, so Tab moves between placeholders).
- `Features/`:
  - `Snippets`: placeholder sessions (Tab / Shift+Tab); Snippets... and New Snippet from Selection open the
    Snippets page of Quill Settings (the latter with `--new-snippet`, a body made by `SnippetBody.FromText`:
    shared indent removed, indents as tabs, marker-like `$` doubled).
  - `SignatureHelp`, `Highlight`: the legacy `ISignatureHelpBroker` and a `TextMarkerTag` tagger.
  - `Execution`: Query.Execute is watched through DTE `CommandEvents` (late bound; BeforeExecute can
    cancel), with SSMS's query start/end events reached by reflection for `ExecutionEvents`; a
    command-filter fallback warns when DTE cannot be hooked. Warning dialog and toast are WPF.
  - `History`: records `ExecutionEvents.Completed`; the history window imports SQL Complete's LiteDB
    file (the extension ships `LiteDB.dll` and `System.Buffers.dll`).
  - `Chrome`: tab and main window captions, environment tab tint, stripe and badge, query status bar
    color, the editor bar margin (on or off for every query window; its text template is split at the
    first `|` into left and right-aligned parts); `ChromeFeature.DatabaseOf(view)` reads the live database.
  - `ResultGrid`: reflection over SSMS's GridControl for the summary bar and Copy as CSV, and row
    stripes (`RowStripes`: a CustomizeCellGDIObjects handler that swaps the background brush of odd
    rows; it runs after SSMS's NULL-cell handler, and the selection highlight still wins).
  - `Crud`: Generate CRUD Procedures opens the script in a new query window on the same connection.
  - `Tabs` (`tabs.*`): every query window gets a `TabState` (from `ChromeFeature.AttachView`) holding a
    `Core/Tabs/TabRecord`: names, connection, created / last edited / last run / closed times. 1.5 s after
    typing stops (and when a run starts) the window is named from its SQL (`TabNamer`, untitled windows only:
    no file, or SSMS's temp file for one, `SQLQuery1.sql` up to SSMS 21 and `~vstka3ridp.sql` in SSMS 22;
    the caption code uses the name as `$File$`, or alone when caption templates are off; SSMS's connection
    suffix is blanked unless `tabs.connectionOnTab`, and moves to the tooltip), its tooltip gets
    the first lines, and the record and text are written by `TabStore` on a worker queue (one write at a
    time; text over `tabs.maxTextKb` is not kept). Double-click on the tab (`DocumentTab.SetDoubleClick`)
    renames it (`CustomName`, kept in the record, so a reopened window and one SSMS recovers get it back;
    "" keeps SSMS's own; an empty rename goes back to the automatic name); the tab context menu
    (IDM_VS_CTXT_EZDOCWINTAB) has Rename, Keep, From SQL and SSMS's name, acting on the tab that was
    right-clicked. SSMS 21 and 22's own Rename Tab (guidSqlStudioCmdSet 594) is taken over by the priority
    command target in `TabListButton` (its caption would sit under Quill's name), and Quill's Rename Tab is
    hidden where SSMS shows its own. The tab list's rows have a right-click menu (switch or reopen,
    rename, automatic name, forget); `TabsFeature.RenameClosed` renames a closed window's record. Closing writes the
    record as closed (or deletes it when empty) before returning, so a normal SSMS exit is not taken for a
    crash. Each SSMS run holds `tabs/sessions/<id>.lock`; at start, records still open under a run whose
    lock is free are marked `Ended` and offered in a toast, and old closed records are removed
    (`tabs.keepClosedDays`). A window SSMS recovers takes its ended record back (`TabsFeature.TakeBack`) when
    its SQL is exactly the record's, it opened with that SQL (a new window starts empty, so typing the same
    query elsewhere takes nothing), and, if connected, it is on the record's server. With `tabs.skipSavePromptOnExit`, `ExitWithoutSaving` sees SSMS about to
    close before its "Save changes?" prompt (a hook on the main window for WM_CLOSE, SC_CLOSE and
    WM_QUERYENDSESSION, and File > Exit through the priority command target): each untitled window with
    unsaved SQL is written to the store and its doc data marked clean (`IVsPersistDocData2.SetDocDataDirty`,
    declared in `Interop/PersistDocData2.cs`), and its record stays open as it closes, so the next start
    offers it back like a window of an SSMS that ended. If SSMS is still usable a few seconds later (the
    prompt for a file was cancelled), they are marked unsaved again. With `tabs.skipSavePromptOnClose`,
    `CloseWithoutSaving` does the same for a window closing: it listens on each query window's frame
    (`IVsWindowFrame2.Advise`), whose `OnClose` comes after the view's own and before the shell releases the
    document and asks to save; and Close All, Close All But This, Close All But Pinned and Close Tabs to the
    Right, which ask about every window before closing any, are seen first through the priority command
    target. Those windows close normally (their records are closed, so Ctrl+Shift+T reopens them); any still
    open once the main window is usable again are marked unsaved again. `TabListWindow` (Quill > Tabs, Ctrl+K Ctrl+T) lists open windows by last
    worked, other document windows, then closed ones, filters on names, connection and SQL
    (`TabSearch`), previews with matches marked, switches (`frame.Show`) or reopens (a file by path, else
    `QueryWindowOpener` with a pending adopt so the new window takes the old record). Its size and divider
    are kept in `%LocalAppData%\Quill\tab-list.txt`. SSMS's message loop runs its own shortcuts for the
    document behind a modeless WPF window before the window sees a key (Up moved the editor's caret, Esc never
    arrived), so `KeyHook` (a WH_GETMESSAGE hook on the UI thread, only while the list is open) takes every key
    message meant for the list off the queue and dispatches it to the list itself. With
    `tabs.ctrlTabSwitcher`, Ctrl+Tab / Ctrl+Shift+Tab (`cmdidNextDocumentNav` / `cmdidPrevDocumentNav`, taken
    by the same priority command target) open the list as a switcher (`TabListWindow.ShowSwitcher`): open
    windows only, in tab order (`TabSwitcher.ViewsInTabOrder`, the DocumentGroups of the shell's
    `ViewManager.WindowProfile`) or most recently used (`TabSwitcher` notes each SEID_DocumentFrame change),
    and letting go of Ctrl (polled with GetAsyncKeyState) switches; with Ctrl already up it switches straight
    away. `TabListButton`
    registers a priority command target for `cmdidShowEzMDIFileMenu` (the shell's window list: Ctrl+Alt+Down
    and, normally, the list button at the end of the tabs) and logs the tab well's buttons once, hooking one
    whose name says it is the window list (`tabs.replaceListButton`).
  - `Updates` (`updates.*`): `UpdateFeature` starts with the other global features; 40 s after SSMS starts,
    then hourly, it asks `Core/Updates/Releases.IsDue` (on start when `checkOnStartup`, else once the last
    check is a day or a week old) and fetches `api.github.com/repos/<repo>/releases` on a worker thread
    (HttpWebRequest, a generic User-Agent; a private repository answers 404, logged once). A release newer
    than this assembly's version (prereleases with `includePrereleases`) gets a toast, at most once a day per
    version and never for a skipped one; what it remembers is in `%LocalAppData%\Quill\updates\state.txt`.
    `UpdateWindow` (the toast's click, or Quill > Check for Updates) shows the notes from their first `##`
    heading, then Update downloads the release's `Quill-Setup.exe` to `%LocalAppData%\Quill\updates`,
    checks its size and the SHA-256 GitHub lists for the asset, and starts it elevated with `/update`. Close
    SSMS Now quits through DTE, so SSMS still asks about unsaved windows.
  - `ObjectExplorer`: in a dark theme, Object Explorer's WinForms tree gets `SetWindowTheme
    ("DarkMode_Explorer")` (arrows, dark selection when unfocused); found by scanning the UI thread's
    windows, as nothing hooks its creation.
    `OpenQueryOnConnect` (the `servers` rows' `openQuery` and `selectDatabase`): Object Explorer has
    no connect event, so a 1 s timer watches the tree for new root nodes (`ObjectExplorerControl.
    AddHierarchy` adds one per connected server). For a SQL Server root it takes the connection the way
    New Query on a node does (ObjectExplorer's `Utils.GetUIConnectionWithDatabaseForNode`, then
    ConnectionDlg's `UIConnectionInfoUtil.SetDatabaseName`) and opens a window with
    `ScriptFactory.CreateNewBlankScript`, one per matching row and database (`Core/Analysis/ServerList`,
    server matching as for environment rules, plus a registered server's name for the server it connects
    to). Roots already there when Quill starts count only during SSMS's first 90 seconds, so a connection
    made at startup still opens its window. Older settings files had `objectExplorer.openQueryRules` and two
    switches instead; `QuillSettings.FromJson` turns them into `servers` rows until a `servers` key is saved
    (they are `[HiddenSetting]`: read, never shown).
    `MyServers`: the My Servers drop-down (end of the Standard toolbar, and Tools > Quill) is one
    `DynamicItemStart` command whose items a priority command target fills in (so it works before
    QuillPackage loads on SSMS 21+), checked when Object Explorer is connected. `RegisteredServers` reads
    `RegisteredServersStore.LocalFileStore` and connects the way View > Registered Servers does
    (RegisteredServersUI's `Utils.ConnectToObjectExplorer`, which prompts for an unsaved password); a name
    that is not registered gets a Windows sign-in `UIConnectionInfo` and `IObjectExplorerService.
    TryConnectToServerWithDialogFallback` (SSMS 21+; the Connect dialog opens when it fails) or the same
    Utils call. At startup the `connectAtStartup` rows connect once SSMS's main window is enabled again
    (its own Connect dialog closed), skipping servers already connected. The settings window gets the
    registered servers in its `--connections` file (`#registered` lines) to offer their names.
    A row's `selectDatabase` also selects the database in the tree: a timer waits until the
    server node has built its folders (`ExplorerHierarchyNode.Expanding` false, `ChildrenEnumerated` true),
    expands Databases with `TreeNode.Expand` (Object Explorer's own background build), waits for that, and
    selects the database node without expanding it. Not `IObjectExplorerService.SynchronizeTree`: right after
    connecting it can reach the Databases node before it is in the tree, and its synchronous enumerate then
    leaves the folder on "expanding..." until refreshed (SSMS 22).
- `Vim/VsVimSurround` (SSMS 21/22 with VsVim; `vim.surround`): vim-surround's `ys{motion}{char}`, `yss`,
  `ds`, `cs` and visual `S`. VsVim has no plugin API and Quill has no reference to it: per SQL view it finds
  VsVim by reflection (the `Vim.IVimTextBuffer` in the text buffer's properties gives `IVim`, and
  `IVim.TryGetVimBuffer` the view's `IVimBuffer`) and listens to `IVimBuffer.KeyInputStart`, which VsVim
  raises for each key before mapping or running it, with a settable `Handled`. It takes `s` only while
  normal mode's `Command` is a lone `y`, `d` or `c` and its command runner waits for more input (so a
  count or a register leaves the keys to VsVim), drops that pending operator with `IMode.OnEnter(None)`
  (normal mode's own reset), and takes the keys after it until the command is complete; `S` in visual
  character and line mode. The keys and the text logic are `Core/Vim/SurroundKeys` and `Surround`
  (quotes pair on the caret's line with SQL's `''` escape; brackets pair across lines and skip strings
  and comments); the edit is one `ITextEdit`, so one undo step. `.` does not repeat it (VsVim's repeat only
  knows its own commands). Any failure turns it off for that view and VsVim keeps every key.
- `QueryWindowMetadata` is the one place that decides a window's connection and database (USE before
  the caret, the live database, the caption, the connect dialog's database).
- Installed by copying the extension folder into each SSMS's `Common7\IDE\Extensions`: either
  `artifacts\Quill-Setup.exe` (below) or `install.ps1` for scripting.

### Installer (`src/Quill.Setup`)

- One exe, built with the solution in Release (`artifacts\Quill-Setup.exe`). It embeds both SSMS layouts
  (`artifacts\ssms\Quill` for 17-20, `artifacts\ssms21\Quill` for 21+) and the VS Code package (`artifacts\vscode\*.vsix`); rebuild the .vsix with
  `npm run package` in `hosts/vscode` when the language server changes.
- Finds SSMS the same way `install.ps1` does (fixed paths for 17-20, vswhere and Program Files for 21+),
  plus VS Code and Azure Data Studio by their `bin\*.cmd`. Shows Quill's state per target (not installed,
  this build, another build: compared by hash) and whether SQL Complete is on there.
- Install/Uninstall act on the ticked targets: copy or remove `Extensions\Quill`, touch
  `extensions.configurationchanged`, clear the per-user MEF cache; VS Code/ADS through
  `--install-extension` / `--uninstall-extension`. Optionally switches SQL Complete off in the SSMS
  versions Quill goes into by renaming its `extension.vsixmanifest` and `.pkgdef` to `*.quill-disabled`
  (the suffix `SSMS19-Setup.ps1` used), then runs `Ssms.exe /setup`; uninstalling Quill renames them back.
- Waits for the affected SSMS to close (checked every second). Writes nothing to the registry and is
  not listed in Installed apps (inventory scanners flag an unsigned entry they do not know): run Setup
  again to update or uninstall. It removes the `HKLM\...\Uninstall\Quill` entry and `Program Files\Quill`
  copy that Setup 0.2.0 and earlier made. Log: `%APPDATA%\Quill\logs\setup.log`. (The personal fonts
  extra registers fonts under `HKLM\...\Fonts`, which is how Windows installs a font.)
- `/update` (Quill's Update in SSMS): ticks only what has Quill, offers no SQL Complete switch or extras,
  says it is waiting for SSMS, and installs by itself once nothing ticked is open. It then offers to open
  the newest SSMS that was open while it waited, through `explorer.exe` so SSMS is not started elevated.
- "Also set up": personal extras, each with its own box. The Release build runs
  `tools/collect-personal.ps1`, which gathers them from the build machine into `artifacts\personal`
  (never in git; `-p:QuillPersonal=false` leaves them out), and Setup offers whatever is there:
  - VsVim (pinned version and SHA-256, cached in `artifacts\vsvim`), installed per user into each ticked
    SSMS 21+ with the VS installer's `VSIXInstaller.exe /quiet /instanceIds:<id>`;
  - the vimrc VsVim reads (first of `.vsvimrc`, `_vsvimrc`, `vsvimrc`, `.vimrc`, `_vimrc`, `vimrc`),
    written to the profile; a different one already there is kept as `*.before-quill`;
  - Vim keys and SSMS 17 shortcuts: Setup writes the SSMS folder to `%APPDATA%\Quill\ssms-shortcuts-pending.txt`
    and Quill (`Features/SsmsShortcuts.cs`) changes those commands' bindings through DTE on the next
    start, so every other shortcut stays (importing a .vssettings would replace them all). VsVim only
    clears the Global and Text Editor scopes, so the "SQL Query Editor" Ctrl keys (E, D, T, R, U) and the
    other keys ViEmu had in 17 are freed for it; Alt+R, Alt+D and Ctrl+Shift+N take over. The unnamed
    database list command cannot be rebound through DTE, so it goes through an export, edit and import of
    the keyboard settings;
  - the look (`environment.visualExperience.*`, `environment.fontsAndColors.*`) and the other options
    of the newest SSMS 21+ `settings.json`, merged key by key into each ticked SSMS 21+ per-user
    `settings.json` (first saved as `settings.json.before-quill`); per-user fonts those settings name
    are carried and installed machine-wide when missing;
  - Quill formatting profiles (and the active one) and `%APPDATA%\Quill\snippets.json`, written to the
    same place (a different file there is kept as `*.before-quill`). The snippets may hold work SQL, which
    is one more reason the personal build is never uploaded.
- The per-row "install just this one" link runs the ticked extras too (their SSMS parts for that SSMS).
- `Quill.ico` / `QuillLogo.png` are drawn by `make-icon.py`.

### VS Code / Azure Data Studio (hosts/vscode + src/Quill.LanguageServer)

- The extension starts the .NET language server and registers it for the `sql` language
  (the mssql extension's language id).
- Formatting is standard LSP (`textDocument/formatting`, `rangeFormatting`, `onTypeFormatting` on `;`),
  so VSCodeVim's `=` (which calls Format Selection) gets the same statement and unit semantics as SSMS.
- The server is hand-written JSON-RPC over stdio (System.Text.Json, no LSP library): `LspServer`
  dispatches one handler per method, and each feature (`ILspFeature`: text sync, formatting, settings)
  registers its handlers and capabilities. Full document sync; positions are UTF-16, like .NET strings.
- Completion (`textDocument/completion`): metadata through Microsoft.Data.SqlClient, cached per server and
  database in the server, loaded in the background (`isIncomplete` until then). The connection comes
  from the mssql extension or ADS when available, else `quill.connections` or Quill: Set Connection
  (integrated security; passwords are never stored). Tab expansions are offered as the first item.
- Quill messages: `quill/formatStatement` {textDocument, position} -> TextEdit[]; `quill/settingsInfo`,
  `quill/ensureSettingsFile` and `quill/reload` -> {directory, settingsPath, profilePath, activeProfile,
  lastError}; server-to-client `quill/status` {message, success} after each format and settings reload.
  `initializationOptions.settingsDirectory` overrides the settings directory.
- Azure Data Studio was retired in February 2026; the extension uses only the plain `vscode` API so
  it still loads there.

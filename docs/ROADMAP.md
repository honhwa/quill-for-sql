# Roadmap

Status of each feature from the SQL Complete options guide. "Done" means implemented and covered by
tests or checked by hand; "Not started" means only the settings model exists.

## Formatting (phase 1)

| Feature | Status | Notes |
| --- | --- | --- |
| Format Document (Ctrl+K, Ctrl+D; vim `gg=G`) | Done | Batches split at GO / SQLCMD lines; a batch with syntax errors is skipped (or the whole format aborts, per `onSyntaxError`) |
| Format Selection (Ctrl+K, Ctrl+F; vim `=`) | Done | Widened to whole statements; innermost statements under the selection |
| Format Current Statement (Ctrl+K, Ctrl+J; vim `==`) | Done | Innermost statement at the caret, spliced into place; if the batch does not parse, the blank-line paragraph around the caret is tried on its own |
| Format on `;` | Done in Core and VS Code; SSMS hook in place | Quiet: does nothing until the statement parses |
| Format on paste | SSMS only | |
| Profile options (SELECT, subqueries, DML, MERGE, CASE, DECLARE, EXEC, routines, triggers, views, CREATE TABLE, control flow, spacing, lists, text case) | Done | Built-in defaults equal Ian's profile; `quill import-devart` converts any SQL Complete profile |
| `noformat` / `endnoformat` regions | Done | |
| Self-check | Done | Output is re-lexed and compared with the input; a mismatch leaves the batch unchanged and reports it |
| Line-level `==` (format one line of a statement) | Not planned | `==` formats the statement under the caret instead |
| Text case "Identifier: as in database" | Needs metadata | Treated as "do not change" until database metadata exists (phase 2) |
| Keyword case while typing | Not started | |
| Compute clause, Labels indent style, CREATE TABLE storage-option stacking, trigger event stacking, MERGE TOP/WITH hints | Not started | Emitted with default spacing; tokens are never lost |

Known differences from SQL Complete are tracked by the fixed-point test: SQL Complete output saved
in `tests/golden/private/` (git-ignored) must come back unchanged from Quill.

## Phase 2: editor features

| Feature | Status |
| --- | --- |
| Completion: tables, views, procedures, functions, columns (through aliases, CTEs, derived tables, #temp, @table), schemas, databases, variables, EXEC parameters, keywords | Done in Core (tests + `quill complete` against a live server); SSMS host written, **not yet run inside SSMS** |
| JOIN suggestions from foreign keys (after JOIN, and after ON), reverse-order setting | Done (same status) |
| Alias generation on commit (initials, ignored prefixes, custom rules, AS, bracketed keywords) | Done (same status) |
| Tab: `*` / `alias.*` to the column list; the statement is then formatted with the profile (stacked by hand if it does not parse yet) | Done (same status) |
| Tab: `alter procedure name` (also function, view, trigger) to the stored definition | Done (same status) |
| Database metadata cache (background load, refresh on schema change, Refresh Suggestions command) | Done in SSMS; VS Code not started |
| Snippets, parameter info, highlight occurrences | Not started |
| Completion in VS Code / ADS | Not started (Core API is host-neutral) |
| Execution warnings (DELETE/UPDATE without WHERE, TRUNCATE, DROP) per environment | Analyzer done in Core and in `quill check`; SSMS dialog not started |
| Tab colors per environment | Not started (settings exist) |
| Notifications for long-running queries | Not started (settings exist) |
| Execution history | Not started (settings exist) |
| SSMS window caption | Not started (settings exist) |
| Result grid summary, copy as CSV | Not started (settings exist) |
| CRUD procedure generation | Not started |

## Hosts

| Host | Status |
| --- | --- |
| SSMS 17-22 (`src/Quill.Ssms`) | Loads in SSMS 19 (the Quill menu appears); features not yet confirmed there |
| VS Code / Azure Data Studio (`src/Quill.LanguageServer`, `hosts/vscode`) | Protocol smoke test passes; not yet loaded in a real editor |
| CLI (`src/Quill.Cli`) | Done |
| Installer (`src/Quill.Setup`, `artifacts\Quill-Setup.exe`) | Builds; detection and file operations checked against a fake SSMS folder; not yet run elevated |

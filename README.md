# Quill for SQL

A T-SQL formatter and IntelliSense for SQL Server Management Studio (17 through 22), VS Code and
Azure Data Studio. It replaces the parts of dbForge SQL Complete that matter here: formatting with
the same profile options, completion, snippets, parameter info, execution warnings, tab colors and
query history. Inside the apps it is just called Quill.

## Build and install

```
dotnet build Quill.slnx -c Release
```

This lays out the SSMS extensions and writes `artifacts\Quill-Setup.exe`, a single installer for
every SSMS, VS Code and Azure Data Studio it finds. Run it as administrator with SSMS closed. To
rebuild the VS Code package, run `npm run package` in `hosts/vscode` first.

## More

- `docs/ARCHITECTURE.md`: how it fits together, per host
- `docs/ROADMAP.md`: features and their status

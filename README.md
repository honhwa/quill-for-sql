# Quill for SQL

A T-SQL formatter and IntelliSense for SQL Server Management Studio (17 through 22), VS Code and
Azure Data Studio. It replaces the parts of dbForge SQL Complete that matter here: formatting with
the same profile options, completion, snippets, parameter info, execution warnings, tab colors and
query history. Inside the apps it is just called Quill.

## Install

Download `Quill-Setup.exe` from the latest release on the Releases page and run it with SSMS closed.
It asks for admin rights and holds everything: Quill for SSMS 17-20 and 21/22, and the VS Code / Azure
Data Studio package (which needs the .NET 8 runtime). It is not code-signed, so Windows may say it
protected your PC: choose More info, then Run anyway.

## Build

```
dotnet build Quill.slnx -c Release
```

This lays out the SSMS extensions and writes `artifacts\Quill-Setup.exe`, a single installer for
every SSMS, VS Code and Azure Data Studio it finds. Run it as administrator with SSMS closed. To
rebuild the VS Code package, run `npm run package` in `hosts/vscode` first.

A Release build on the author's machine also embeds personal extras (vimrc, VsVim, fonts, SSMS look
and options, from `tools/collect-personal.ps1`); `-p:QuillPersonal=false` leaves them out.

## Release

```
tools/release.sh 0.2.0
```

From WSL on main: sets the version, rebuilds the VS Code package, builds and tests, tags, pushes, and
publishes a GitHub release whose one asset is the shareable `Quill-Setup.exe` (no personal extras).
The personal build is written to `artifacts/release/Quill-Setup-Personal.exe` and never uploaded.

## More

- `docs/ARCHITECTURE.md`: how it fits together, per host
- `docs/ROADMAP.md`: features and their status

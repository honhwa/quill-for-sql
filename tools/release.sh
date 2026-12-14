#!/usr/bin/env bash
# Publishes a GitHub release of Quill with one asset, Quill-Setup.exe, which holds every part: the SSMS 17-20
# and 21+ extensions and the VS Code / Azure Data Studio package. That asset is built without the personal
# Advanced extras (vimrc, VsVim, fonts, SSMS look and options), so it can be shared. The personal build is
# made too, as artifacts/release/Quill-Setup-Personal.exe, and never uploaded: some of those fonts are not
# ours to redistribute.
#
#   tools/release.sh 0.2.0           build, test, commit "Release v0.2.0", tag, push, publish
#   tools/release.sh 0.2.0 --draft   the same, but the GitHub release stays a draft
#
# Runs in WSL with the Windows dotnet (dotnet.exe) and the WSL node in hosts/vscode. The version goes into
# Directory.Build.props (every assembly, Setup included) and hosts/vscode/package.json (the .vsix, which
# Setup compares by version; SSMS installs are compared by file fingerprint).
set -euo pipefail

die() { echo "release: $*" >&2; exit 1; }

version=${1:-}
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "usage: tools/release.sh <major.minor.patch> [--draft]"
draft=()
[[ ${2:-} == --draft ]] && draft=(--draft)

root=$(git rev-parse --show-toplevel)
cd "$root"
DOTNET="/mnt/c/Program Files/dotnet/dotnet.exe"
POWERSHELL=/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe
[[ -x $DOTNET ]] || die "no Windows dotnet at $DOTNET"
command -v gh >/dev/null || die "gh (GitHub CLI) is not installed"
gh auth status >/dev/null 2>&1 || die "gh is not signed in: run gh auth login"

[[ $(git branch --show-current) == main ]] || die "release from main"
[[ -z $(git status --porcelain) ]] || die "the working tree has changes: commit or stash them first"
git fetch -q origin
[[ $(git rev-parse HEAD) == $(git rev-parse origin/main) ]] || die "main and origin/main differ: push or pull first"
git rev-parse -q --verify "refs/tags/v$version" >/dev/null && die "tag v$version already exists"
previous=$(git describe --tags --abbrev=0 --match 'v*' 2>/dev/null || true)

# Until the release commit exists, a failure puts the version files back.
committed=
restore() { [[ -z $committed ]] && git checkout -q -- Directory.Build.props hosts/vscode/package.json hosts/vscode/package-lock.json 2>/dev/null || true; }
trap restore EXIT

echo "== version $version"
sed -i -E "s|<Version>[^<]*</Version>|<Version>$version</Version>|" Directory.Build.props
(cd hosts/vscode && npm version "$version" --no-git-tag-version --allow-same-version >/dev/null)

echo "== VS Code package"
# npm run package publishes the language server with "dotnet": point that at the Windows one.
shim=$(mktemp -d)
printf '#!/bin/sh\nexec "%s" "$@"\n' "$DOTNET" > "$shim/dotnet"
chmod +x "$shim/dotnet"
rm -f artifacts/vscode/*.vsix # Setup embeds every .vsix in the folder
(cd hosts/vscode && PATH="$shim:$PATH" npm run --silent package)
rm -rf "$shim"
[[ -f artifacts/vscode/quill-sql-$version.vsix ]] || die "no artifacts/vscode/quill-sql-$version.vsix"

mkdir -p artifacts/release
rm -f artifacts/release/*.exe
setup=artifacts/release/Quill-Setup.exe
personal_setup=artifacts/release/Quill-Setup-Personal.exe

echo "== build (Release, shareable: no personal extras)"
"$DOTNET" build "$(wslpath -w Quill.slnx)" -c Release -p:QuillPersonal=false -nologo -v:q -clp:NoSummary
[[ ! -d artifacts/personal ]] || die "artifacts/personal still exists after a build without personal extras"
cp artifacts/Quill-Setup.exe "$setup"
echo "== tests"
"$DOTNET" test "$(wslpath -w tests/Quill.Core.Tests/Quill.Core.Tests.csproj)" -c Release --no-build -nologo -v:q

echo "== build (Release, personal: kept on this machine)"
"$DOTNET" build "$(wslpath -w src/Quill.Setup/Quill.Setup.csproj)" -c Release -nologo -v:q -clp:NoSummary
cp artifacts/Quill-Setup.exe "$personal_setup"

file_version=$("$POWERSHELL" -NoProfile -Command "(Get-Item '$(wslpath -w $setup)').VersionInfo.FileVersion" | tr -d '\r')
[[ $file_version == "$version".* ]] || die "$setup has version $file_version, expected $version"
"$POWERSHELL" -NoProfile -Command "\$a = [Reflection.Assembly]::LoadFile('$(wslpath -w "$root/$setup")'); if (\$a.GetManifestResourceNames() -like 'Personal/*') { exit 1 }" \
    || die "$setup contains personal extras"
echo "== $setup $file_version, $(du -h "$setup" | cut -f1), no personal extras"
echo "== $personal_setup $(du -h "$personal_setup" | cut -f1), with: $(ls artifacts/personal 2>/dev/null | grep -v '\.txt$' | tr '\n' ' ')"

echo "== commit, tag, push"
git add Directory.Build.props hosts/vscode/package.json hosts/vscode/package-lock.json
git commit -q -F - <<EOF
Release v$version

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
EOF
committed=1
git tag -a "v$version" -m "Quill $version"
git push -q origin main "v$version"

echo "== GitHub release"
notes=$(mktemp)
{
    echo "Download **Quill-Setup.exe** and run it. It asks for admin rights and holds everything: Quill for SSMS 17-20 and 21/22 and the VS Code / Azure Data Studio package."
    echo
    echo "Windows may say it protected your PC, because the file is not code-signed: choose More info, then Run anyway. Close SSMS before installing."
    echo
    echo "The VS Code / Azure Data Studio package needs the .NET 8 runtime (or newer) on that machine."
    echo
    if [[ -n $previous ]]; then
        echo "## Changes since $previous"
        echo
        git log --no-merges --format='- %s' "$previous..HEAD" | grep -v '^- Release v' || echo "- Rebuilt"
    else
        echo "First release."
    fi
} > "$notes"
# The tag must already be on GitHub, or gh would make one from main (older gh has no --verify-tag).
git ls-remote --exit-code --tags origin "refs/tags/v$version" > /dev/null || die "tag v$version is not on origin"
gh release create "v$version" "$setup" --title "Quill $version" --notes-file "$notes" "${draft[@]}"
rm -f "$notes"
echo "== done: $(gh release view "v$version" --json url --jq .url)"
echo "   personal build (not uploaded): $root/$personal_setup"

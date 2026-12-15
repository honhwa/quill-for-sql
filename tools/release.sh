#!/usr/bin/env bash
# Starts a release of Quill: sets the version, builds and tests the shareable build here first, makes the
# personal build (artifacts/release/Quill-Setup-Personal.exe, never uploaded: some of its fonts are not ours
# to redistribute), then commits "Release v<version>", tags it and pushes. The tag starts the Release
# workflow (.github/workflows/release.yml), which builds Quill-Setup.exe again on GitHub, has it signed and
# publishes the release. See docs/RELEASING.md.
#
#   tools/release.sh 0.3.0
#
# Runs in WSL with the Windows dotnet (dotnet.exe) and the WSL node in hosts/vscode. The version goes into
# Directory.Build.props (every assembly, Setup included) and hosts/vscode/package.json (the .vsix, which
# Setup compares by version; SSMS installs are compared by file fingerprint).
set -euo pipefail

die() { echo "release: $*" >&2; exit 1; }

version=${1:-}
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "usage: tools/release.sh <major.minor.patch>"

root=$(git rev-parse --show-toplevel)
cd "$root"
DOTNET="/mnt/c/Program Files/dotnet/dotnet.exe"
POWERSHELL=/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe
[[ -x $DOTNET ]] || die "no Windows dotnet at $DOTNET"

[[ $(git branch --show-current) == main ]] || die "release from main"
[[ -z $(git status --porcelain) ]] || die "the working tree has changes: commit or stash them first"
git fetch -q origin
[[ $(git rev-parse HEAD) == $(git rev-parse origin/main) ]] || die "main and origin/main differ: push or pull first"
git rev-parse -q --verify "refs/tags/v$version" >/dev/null && die "tag v$version already exists"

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

echo "== pushed v$version: GitHub Actions builds, signs and publishes the release"
echo "   https://github.com/$(git remote get-url origin | sed -E 's#(git@github.com:|https://github.com/)##; s#\.git$##')/actions/workflows/release.yml"
echo "   personal build (not uploaded): $root/$personal_setup"

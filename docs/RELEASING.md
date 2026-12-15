# Releasing

## Making a release

From WSL, on an up-to-date `main` with no uncommitted changes:

```
tools/release.sh 0.3.0
```

The script sets the version in `Directory.Build.props` and `hosts/vscode/package.json`, builds and tests
the shareable build, and makes the maintainer's personal Setup in `artifacts/release` (never uploaded).
Then it commits "Release v0.3.0", tags `v0.3.0` and pushes.

The tag starts the [Release workflow](../.github/workflows/release.yml) on a GitHub-hosted Windows
runner. It builds and tests again from the tag and publishes the GitHub release with `Quill-Setup.exe`
and the changes since the last tag. Installed copies of Quill for SSMS find the new version within a day.

To try a build without releasing, run the workflow by hand: Actions > Release > Run workflow. The
installer is attached to the run as an artifact.

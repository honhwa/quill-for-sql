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
runner. It builds and tests again from the tag, has SignPath sign `Quill-Setup.exe` (once that is set
up, below), and publishes the GitHub release with the changes since the last tag. Installed copies of
Quill for SSMS find the new version within a day.

To try a build without releasing, run the workflow by hand: Actions > Release > Run workflow. The
installer is attached to the run as an artifact.

## Code signing

Releases are signed through the [SignPath Foundation](https://signpath.org), which signs open-source
projects for free. Setting it up, once:

1. Turn on two-factor authentication for your GitHub account. SignPath requires it for everyone who
   works on a signed project, on GitHub and on SignPath.
2. Apply at [signpath.org/apply](https://signpath.org/apply) with the repository URL. They check that
   the project is open source, maintained, already released and documented, and that the README has a
   code signing policy (it does).
3. Once accepted, in SignPath:
   - Add the predefined trusted build system **GitHub.com** to the organization and link it to the
     project.
   - Set the project's repository URL to `https://github.com/ianwitherow/quill-for-sql`, and use the
     slug `quill-for-sql`.
   - Paste [.github/signpath/artifact-configuration.xml](../.github/signpath/artifact-configuration.xml)
     as the project's default artifact configuration.
   - Make a release signing policy with the slug `release-signing`, origin verification and trusted
     build system verification on, and yourself as approver.
   - Create an API token for a user with submitter permission on that policy.
4. In GitHub, Settings > Secrets and variables > Actions:
   - secret `SIGNPATH_API_TOKEN`: the token
   - variable `SIGNPATH_ORGANIZATION_ID`: your SignPath organization ID
   - variables `SIGNPATH_PROJECT_SLUG` and `SIGNPATH_SIGNING_POLICY_SLUG`, only if you chose other slugs

From then on, each release waits up to four hours for you to approve its signing request in SignPath,
then publishes the signed installer.

Setup carries Quill's own DLLs and QuillSettings.exe inside it, and those stay unsigned for now; only
`Quill-Setup.exe` itself is signed. Signing them too would take a second signing request before Setup
is built. SignPath asks for as much coverage as practical, so this may come up.

The metadata in the artifact configuration has to match `Directory.Build.props` (product, version,
company, copyright). If one of those changes, change the configuration in SignPath too.

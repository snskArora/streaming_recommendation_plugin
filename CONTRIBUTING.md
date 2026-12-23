# Contributing

Thanks for helping! Issues and pull requests are welcome in English or Italian.
Questions and ideas go to [Discussions](https://github.com/snskArora/streaming_recommendation_plugin/discussions);
security problems are reported privately, see [SECURITY.md](SECURITY.md).

## Requirements

- .NET SDK 10 (the version in `global.json`)
- Node.js 26 (tests of the web client and of the release script)
- ImageMagick 7 (only to redraw the banner: `assets/render-logo.sh`)
- Docker with Docker Compose (for the test servers)
- PowerShell: Windows PowerShell 5.1 or PowerShell 7 (`pwsh` on Linux/macOS) for the test-server scripts
- ffmpeg (to generate the sample library)

## Build and test

```bash
dotnet build Jellyfin.Plugin.RatingsRecommendations.sln -c Release   # net10.0, Jellyfin 12
dotnet test Jellyfin.Plugin.RatingsRecommendations.sln -c Release
node --test tests/web/ratings.test.cjs                              # web client script (ratings.js) on a minimal DOM
dotnet format Jellyfin.Plugin.RatingsRecommendations.sln --verify-no-changes
./build.sh --only jf12   # zip in artifacts/, unpacked files in artifacts/staging/jf12/
```

Analyzer warnings are errors. The engine (`src/RatingsRecs.Engine`) must not reference any Jellyfin package; a test checks it.

## Test servers

Two throw-away Jellyfin servers bound to `127.0.0.1` only, with a small fictional library:

```powershell
.\docker\make-sample-library.ps1          # 12 invented movies + 2 series, 5-second clips
.\docker\setup-server.ps1 -Server 10.11   # http://localhost:8811
.\docker\setup-server.ps1 -Server 12      # http://localhost:8812  ($env:JF12_TAG='12.2' for another 12.x)
.\docker\deploy.ps1 -Server all           # build and install the plugin, restart the servers
.\docker\status.ps1                       # plugin status on both servers
.\docker\test-api.ps1                     # end-to-end API checks on both servers (-SkipRestart to go faster)
```

Test credentials are in `docker/.env.example`; copy it to `docker/.env` (git-ignored) to change them.
Server state lives in `docker/.data/` (git-ignored); delete it to start from scratch.

If Windows refuses to run the scripts, allow local scripts for your user once:

```powershell
Set-ExecutionPolicy -Scope CurrentUser RemoteSigned
```

## Conventions

- Code, identifiers and comments in English; UI strings in English **and** Italian.
- Version-specific code (Jellyfin 10.11 vs 12) only behind the internal gateways in `Compat/` (`#if JF12`).
- No outgoing network calls; no new dependencies without discussing them in an issue first.
- Commits follow [Conventional Commits](https://www.conventionalcommits.org/): `feat:`, `fix:`, `test:`, `docs:`, `chore:`.
- Update `CHANGELOG.md` under `Unreleased`, written for Jellyfin users: what changes for them, in plain words.
  Developer-only changes go last, under `### For developers`. This text becomes the Release notes.

## Translations

UI strings live in `src/Jellyfin.Plugin.RatingsRecs/Web/i18n/`:

- `<lang>.json` — web client (thumbs, "For you" page, home rows);
- `config-<lang>.json` — settings page (keep the dash: a name like `config.it.json` would become a satellite assembly).

To add a language, copy the two English files, translate the values (not the keys), add the two-letter code to
`WebAssets.Languages` and open a pull request. A test checks that every language has the same keys as English.
Status messages on the settings page come from the server log and stay in English.

## Releases (maintainers)

One command, on an up-to-date, clean `main`:

```bash
./scripts/release.sh X.Y.Z
```

It checks the branch, the working tree, that `main` equals `origin/main` and that the version is new and higher than the
last one, lists the commits going into the release, asks for confirmation and pushes the tag `vX.Y.Z`. Nothing is edited
by hand: no version bump, no changelog section.

The commit being tagged must not contain a skip marker such as `[skip ci]` anywhere in its message, not even as quoted text: GitHub then skips every workflow for it, the release included. The script refuses such a commit.

`.github/workflows/release.yml` then:

1. checks that the tag is on `main` and runs the tests;
2. writes the release notes from the commit titles since the previous release (the fork's first release starts at the
   tag `fork-base`) with [release-changelog-builder-action](https://github.com/mikepenz/release-changelog-builder-action)
   and `.github/changelog.json`: `feat` commits go under "Added", `fix` and `perf` under "Fixed", anything without a
   type under "Other"; `build`, `chore`, `ci`, `docs`, `refactor`, `revert`, `style` and `test` commits are left out.
   If the action gives nothing, the plain commit titles are used, so the notes never block a release;
3. builds the zip (version `X.Y.Z.0`, reproducible) with those notes as the `changelog` of `meta.json`;
4. publishes the GitHub Release with the zip and its `.sha256` file;
5. adds the version on top of `manifest.json` and writes it into `build.yaml`, with one bot commit on `main`
   (`git pull` afterwards);
6. downloads the zip again and checks its MD5 against the manifest.

Because the notes come from the commit titles, write them for users: `<type>(<modules>): what changes`.
To see the notes before releasing, run the **Changelog preview** workflow from the Actions tab; it releases nothing.

One tag at a time: wait for the Release workflow to finish before pushing the next one, and do not push to `main`
meanwhile. Never edit the `versions` of `manifest.json` by hand. Its `description` and `overview` are not touched by the
workflow: keep them equal to `build.yaml`. Workflows get read-only permissions by default; each job asks for what it needs.

Releases are immutable: once published, a Release's files cannot be replaced, and its tag cannot be moved, deleted while
the Release exists, or reused after deleting it. If the workflow fails after the Release was published (for example the
manifest push was rejected), keep the Release and use "Re-run failed jobs": the run skips the existing Release, adds the
manifest entries and checks the published zips against them. A Release with wrong contents is never fixed in place:
publish the next patch version.

After a release, check it like a new user would on a clean server (port 8822, its own data folder):

```powershell
.\docker\setup-server.ps1 -Server clean-12
.\docker\install-deps.ps1 -Server clean-12 -Plugins 'File Transformation,Rate & Recommend'
.\docker\test-api.ps1 -Server clean-12
```

The plugin comes from the published manifest, never from the working tree. These PowerShell helpers come from the
original project and have not been run since the fork dropped the Jellyfin 10.11 build: expect to adjust them.

To check a published zip, compare its SHA-256 with the `.sha256` file of the Release (`Get-FileHash` or `sha256sum`).
Zips rebuilt locally are reproducible only with the same tools as the workflow (`build.sh` on Ubuntu 24.04, the SDK of
`global.json`); `build.ps1` packs the same files with a different zip writer, so its checksums differ.

The helpers are in `scripts/release.mjs` (Node, no dependencies); `node --test scripts/release.test.mjs` runs their tests.

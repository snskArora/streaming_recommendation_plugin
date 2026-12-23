# Contributing

Thanks for helping! Issues and pull requests are welcome in English or Italian.
Questions and ideas go to [Discussions](https://github.com/snskArora/streaming_recommendation_plugin/discussions);
security problems are reported privately, see [SECURITY.md](SECURITY.md).

## Requirements

- .NET SDK 9 and 10
- Docker with Docker Compose (for the test servers)
- PowerShell: Windows PowerShell 5.1 or PowerShell 7 (`pwsh` on Linux/macOS) for the test-server scripts
- ffmpeg (to generate the sample library)

## Build and test

```bash
dotnet build Jellyfin.Plugin.RatingsRecommendations.sln -c Release   # builds net9.0 (Jellyfin 10.11) and net10.0 (Jellyfin 12)
dotnet test Jellyfin.Plugin.RatingsRecommendations.sln -c Release
node --test tests/web/ratings.test.cjs                              # web client script (ratings.js) on a minimal DOM
dotnet format Jellyfin.Plugin.RatingsRecommendations.sln --verify-no-changes
./build.ps1   # or ./build.sh: zips in artifacts/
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

1. On `main`: rename `## [Unreleased]` in `CHANGELOG.md` to `## [X.Y.Z] - YYYY-MM-DD` (and start a new empty
   `Unreleased`). Commit and push.
2. Push the tag: `git tag vX.Y.Z && git push origin vX.Y.Z`. One tag at a time: wait for its Release workflow to finish
   before pushing the next one (a queued run is cancelled by a newer one), and do not push to `main` meanwhile.

`.github/workflows/release.yml` then checks that the tag is on `main` and that the CHANGELOG section exists, runs the
tests, builds both zips (version `X.Y.Z.0`, reproducible), publishes the GitHub Release with the zips and their
`.sha256` files, adds the two new entries on top of `manifest.json` (Jellyfin 12 first) with a bot commit on `main`,
and finally downloads the zips again to check their MD5 against the manifest. Never edit the `versions` of
`manifest.json` by hand. Its `description` and `overview` are not touched by the workflow: keep them equal to `build.yaml`.
The workflow pushes to `main` with a normal push: the "Protect main" ruleset only blocks force pushes and deleting the
branch. Workflows get read-only permissions by default; each job asks for what it needs.

Releases are immutable: once published, a Release's files cannot be replaced, and its tag cannot be moved, deleted while
the Release exists, or reused after deleting it. If the workflow fails after the Release was published (for example the
manifest push was rejected), keep the Release and use "Re-run failed jobs": the run skips the existing Release, adds the
manifest entries and checks the published zips against them. A Release with wrong contents is never fixed in place:
publish the next patch version.

After a release, check it like a new user would on two clean servers (ports 8821 and 8822, separate data folders):

```powershell
.\docker\setup-server.ps1 -Server clean-10.11
.\docker\install-deps.ps1 -Server clean-10.11 -Plugins 'File Transformation,Rate & Recommend'
.\docker\test-api.ps1 -Server clean-10.11
```

(the same with `clean-12`). The plugin comes from the published manifest, never from the working tree.

To check a published zip, compare its SHA-256 with the `.sha256` file of the Release (`Get-FileHash` or `sha256sum`).
Zips rebuilt locally are reproducible only with the same tools as the workflow (`build.sh` on Ubuntu 24.04, the SDK of
`global.json`); `build.ps1` packs the same files with a different zip writer, so its checksums differ.

The helpers are in `scripts/release.mjs` (Node, no dependencies); `node --test scripts/release.test.mjs` runs their tests.

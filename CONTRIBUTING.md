# Contributing

Thanks for helping! Issues and pull requests are welcome in English or Italian.
Questions and ideas go to [Discussions](https://github.com/snskArora/streaming_recommendation_plugin/discussions);
security problems are reported privately, see [SECURITY.md](SECURITY.md).

## Requirements

- .NET SDK 10 (the version in `global.json`)
- Node.js 26 (tests of the web client and of the release script)
- ImageMagick 7 (only to redraw the banner: `assets/render-logo.sh`)
- Only for the Docker test servers of the original project (see below): Docker with Docker Compose, PowerShell (Windows PowerShell 5.1 or `pwsh` 7) and ffmpeg

## Build and test

```bash
dotnet build Jellyfin.Plugin.RatingsRecommendations.sln -c Release   # net10.0, Jellyfin 12
dotnet test Jellyfin.Plugin.RatingsRecommendations.sln -c Release
node --test tests/web/ratings.test.cjs                              # web client script (ratings.js) on a minimal DOM
node --test scripts/release.test.mjs                                # release helpers and the release-notes rules
dotnet format Jellyfin.Plugin.RatingsRecommendations.sln --verify-no-changes
./build.sh --only jf12   # zip in artifacts/, unpacked files in artifacts/staging/jf12/
```

Analyzer warnings are errors. The engine (`src/RatingsRecs.Engine`) must not reference any Jellyfin package; a test checks it.

## Test servers

The fork is tested on a real Jellyfin 12 server. To try a build there, run `./build.sh --only jf12 --version X.Y.Z.N` and copy the files of `artifacts/staging/jf12/` into a new folder `plugins/RatingsRecs_X.Y.Z.N/` of the server's configuration folder, then restart Jellyfin.

The `docker/` folder holds the throw-away test servers of the original project (PowerShell scripts, bound to `127.0.0.1`, with a small fictional library). They have not been run since the fork and still assume a Jellyfin 10.11 server next to the 12 one: expect to adjust them.

```powershell
.\docker\make-sample-library.ps1          # 12 invented movies + 2 series, 5-second clips
.\docker\setup-server.ps1 -Server 12      # http://localhost:8812  ($env:JF12_TAG='12.2' for another 12.x)
.\docker\deploy.ps1 -Server 12            # build and install the plugin, restart the server
.\docker\status.ps1                       # plugin status
.\docker\test-api.ps1                     # end-to-end API checks (-SkipRestart to go faster)
```

Test credentials are in `docker/.env.example`; copy it to `docker/.env` (git-ignored) to change them.
Server state lives in `docker/.data/` (git-ignored); delete it to start from scratch.

## Conventions

- Code, identifiers and comments in English; UI strings in English **and** Italian.
- Version-specific code only behind the internal gateways in `Compat/` (`#if JF12`). The Jellyfin 10.11 branches of the original project are kept but no longer built.
- No outgoing network calls; no new dependencies without discussing them in an issue first.
- Commit titles follow [Conventional Commits](https://www.conventionalcommits.org/) in the form `<type>(<modules>): description`, for example `fix(quiz,web): ...`. Write the description for Jellyfin users: what changes for them, in plain words. The release notes are generated from the titles of `feat`, `fix` and `perf` commits (see [Releases](#releases-maintainers)); there is no changelog to edit by hand.

## Translations

UI strings live in `src/Jellyfin.Plugin.RatingsRecs/Web/i18n/`:

- `<lang>.json` — web client (rating selector, taste quiz, "For you" page, home rows);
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
   If the action fails, `scripts/plain-notes.sh` gives the same commits as a plain list, and a release made only of
   left-out commits says "No user-facing changes": the notes never block a release;
3. builds the zip (version `X.Y.Z.0`, reproducible) with those notes as the `changelog` of `meta.json`;
4. publishes the GitHub Release with the zip and its `.sha256` file;
5. adds the version on top of `manifest.json` and writes it into `build.yaml`, with one bot commit on `main`
   (`git pull` afterwards);
6. downloads the zip again and checks its MD5 against the manifest.

Because the notes come from the commit titles, write them for users: `<type>(<modules>): what changes`.
`release.sh` prints the lines the notes will hold before it asks for confirmation. To see them grouped as on the release page, run the **Changelog preview** workflow from the Actions tab; it releases nothing.

One tag at a time: wait for the Release workflow to finish before pushing the next one, and do not push to `main`
meanwhile. Never edit the `versions` of `manifest.json` by hand. Its name, `description` and `overview` are not touched by
the workflow: keep them equal to `build.yaml` (a test of `scripts/release.test.mjs` checks it). Workflows get read-only
permissions by default; each job asks for what it needs.

Treat a published Release as final: servers may already have installed its zip, and `manifest.json` holds its checksum. Do not replace its files, and do not move or reuse its tag. If the workflow fails after the Release was published (for example the manifest push was rejected), keep the Release and use "Re-run failed jobs": the run skips the existing Release, adds the manifest entries and checks the published zips against them. A Release with wrong contents is never fixed in place: publish the next patch version. GitHub can enforce all this with "release immutability" in the repository settings; it is not switched on for this repository.

After a release, check it like a new user would: on a server without the plugin, install it from the published
manifest (never from the working tree) and go through the quick start of the README. The original project's helpers
for this (`docker/setup-server.ps1 -Server clean-12`, `install-deps.ps1`, `test-api.ps1`) are still in `docker/`, with
the caveat above.

To check a published zip, compare its SHA-256 with the `.sha256` file of the Release (`Get-FileHash` or `sha256sum`).
Zips rebuilt locally are reproducible only with the same tools as the workflow (`build.sh` on Ubuntu 24.04, the SDK of
`global.json`); `build.ps1`, the original project's Windows build script, packs the same files with a different zip
writer, so its checksums differ; it has not been run since the fork.

The helpers are in `scripts/` (`release.sh`, `release.mjs`, `plain-notes.sh`; Node and bash, no dependencies);
`node --test scripts/release.test.mjs` runs their tests.

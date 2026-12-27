# CLAUDE.md — Rate & Recommend (Jellyfin plugin)

## Goal
Jellyfin 12 server plugin, hard fork of NotEnjoyingThis/jellyfin-plugin-ratings-recommendations 1.0.3 (GPL-3.0). It replaces the Favorites heart in the web client with a 4-level rating (stored levels -3 Dislike, -1 Okay okay, 1 Like, 3 Super like; default scores -3 / +0.5 / +1 / +3), mirrors ratings onto native `UserItemData`, computes local content-based recommendations per user, and onboards users with a taste quiz.

**The original specification is [docs/DESIGN.md](docs/DESIGN.md)** (Italian). Everything the fork does differently is a numbered row in [docs/NOTES.md](docs/NOTES.md) → "Deviazioni dal design" (rows 47 and up are the fork's); keep that table updated.

## Fixed identifiers — NEVER change
- Plugin GUID: **`ddcab9c0-59ec-4174-8b9b-c4e2558976a4`** (Plugin.cs, build.yaml, meta.json, manifest.json, configPage.html, tests)
- Assembly / technical name: `Jellyfin.Plugin.RatingsRecs`, routes under `/RatingsRecs/`, data folder `Jellyfin.Plugin.RatingsRecs`; catalog name "Rate & Recommend". Never install next to the upstream plugin.
- Repository: https://github.com/snskArora/streaming_recommendation_plugin (GPL-3.0)
- Manifest URL: https://raw.githubusercontent.com/snskArora/streaming_recommendation_plugin/main/manifest.json

## Build
- One build: `jf12`, `net10.0`, Jellyfin packages pinned 12.0.0 (compile-only), targetAbi 12.0.0.0, symbol `JF12`. SDK from `global.json`.
- Package versions, targetAbi and symbols live in `Directory.Build.targets`; the plugin version in `build.yaml` is written by the release workflow.
- `#if JF12` / `#if JF10_11` only inside `Compat/` and the JF12-only files in `Similar/`. The `JF10_11` branches are dead code left in place on purpose.
- `src/RatingsRecs.Engine` has NO Jellyfin dependency; the plugin compiles its sources in (single DLL in the zip). A test enforces this.

## Commands
```bash
dotnet build  Jellyfin.Plugin.RatingsRecommendations.sln -c Release
dotnet test   Jellyfin.Plugin.RatingsRecommendations.sln -c Release
dotnet format Jellyfin.Plugin.RatingsRecommendations.sln --verify-no-changes   # warnings are errors
node --test tests/web/ratings.test.cjs      # web client on a minimal DOM (Node 26)
node --test scripts/release.test.mjs
node --check src/Jellyfin.Plugin.RatingsRecs/Web/ratings.js
./build.sh --only jf12 [--version X.Y.Z.N]  # zip in artifacts/, unpacked DLL + meta.json in artifacts/staging/jf12/
./assets/render-logo.sh                     # banner and social preview (ImageMagick 7)
./scripts/release.sh X.Y.Z                  # the USER runs this: checks, then pushes the tag
```
The `docker/*.ps1` test-server helpers come from upstream, need `pwsh`, and have not been run since the fork.

## Layout
```
src/RatingsRecs.Engine/            pure engine (DTO in, ranking + explanations out; deterministic given seed)
src/Jellyfin.Plugin.RatingsRecs/   Plugin, ServiceRegistrator, Compat/, Libraries/ (included-libraries scope), Quiz/,
                                   Ratings/, Recommendations/, Api/, Configuration/configPage.html, Web/ratings.js|css, Web/i18n/
tests/RatingsRecs.Engine.Tests/    xUnit, engine
tests/RatingsRecs.Plugin.Tests/    xUnit (store, API, quiz, library scope)
tests/web/                         ratings.test.cjs + minidom.cjs (no dependencies)
assets/                            logo.png, social-preview.png (render-logo.sh)
.github/                           ci.yml, release.yml (tag vX.Y.Z), changelog-preview.yml, changelog.json
scripts/                           release.sh, release.mjs, plain-notes.sh; release.test.mjs covers them and changelog.json
```

## Conventions
- Reply to the user in English. Code, identifiers and comments in English; UI strings in English and Italian via `Web/i18n/*.json` (both files must hold the same keys; a test checks it).
- Analyzers from the official template (StyleCop, Serilog, Multithreading) with `TreatWarningsAsErrors`.
- Tests first for engine, rating store and quiz. Never call work done unless the build, all tests and the format check pass.
- Commit titles are Conventional Commits in the form `<type>(<modules,comma,separated>): description`, written for users: **the release notes are generated from them** (`feat` → Added, `fix`/`perf` → Fixed, other types left out).
- The user commits, pushes and tags. No push, tag or publish without the user's request.
- No outgoing network calls, no direct DB writes (server APIs only), no heavy work inside HTTP requests. Known exception, open for a decision: `QuizService.Next` lists the user's library in the request (once per batch of titles) and reads what every user played at most every 10 minutes.
- Every data endpoint authenticated; user from the token (admins may target others); respect library access and parental control. Only `/RatingsRecs/Web/*` (script, stylesheet, settings texts) is public: it carries no user data. All library reads go through `ILibraryGateway`, which is the scoped gateway: only the libraries ticked in the settings exist for the plugin.
- No new NuGet/JS dependency without asking. Hooks (web injection, Home Screen Sections, the 12 provider) must self-disable on failure, log it and show it on the settings page. In `ratings.js` every part runs in its own `step()`; nothing may throw into jellyfin-web.
- `manifest.json` `versions` and the version in `build.yaml` are only written by the release pipeline. There is no hand-written changelog. The name, overview and description of `build.yaml` and `manifest.json` are kept equal by hand (a test checks it).
- `docs/NOTES.md` deviations, plus the git-ignored `decision.md` (user decisions) and `pad.md` (implementation decisions), are where reasoning is recorded, not code comments.

## Things that bite
- The plugin lists the library without image data (`EnableImages = false`): read images from `GetItem(id)`, not from listed items.
- jellyfin-web replaces `document.createElement(tag, is)` with a version that only accepts a string: create its custom elements from markup (`createIs` in `ratings.js`).
- The home rows, the "Similar" row and the "For you" grid use jellyfin-web 12.4's own card and scroller markup, read from its bundle; Jellyfin 12.4 also draws some cards with React components whose heart button is only identifiable by its icon. Recheck all of this on every Jellyfin upgrade.
- Signing in as another user does not reload the page: per-user client state must reset in `checkUser()`, and `request()` drops an answer that arrives after the account changed.
- GitHub skips every push-triggered workflow, tag pushes included, when the head commit's message contains `[skip ci]` (or a sibling marker) anywhere, even quoted. `release.sh` refuses such a commit.
- In release-changelog-builder-action v6.6 a transformer rewrites the commit title, not the rendered line: the patterns in `.github/changelog.json` have no leading `- `. `scripts/release.test.mjs` applies the file the way the action does; keep it in step when the action is upgraded.
- Never use the `IsPlayed` query filter for series or seasons: compute "fully watched" from the episodes.
- Web client checks must cover the **Modern and Legacy** layouts (Settings → Display) and the Android app (it wraps the web client; no hover there).

## Status
- 1.1.0, the fork's first release, was published on 2026-12-23 (UTC): rating scale, library filter, rating from posters with colours, native home rows and home order, taste quiz. Its release notes still carry the `type(modules):` prefixes; the rule was fixed afterwards.
- Not verified anywhere yet: the Legacy layout, the Android and iOS apps, a restricted (parental control) user, the Home Screen Sections path and the `docker/*.ps1` helpers.
- Phase 2 (not started): rows "Because you liked X", "Top picks in [genre]", "New for you", and a "How was it?" prompt after finishing a title. Out of scope: Android TV, themes, any outside service.

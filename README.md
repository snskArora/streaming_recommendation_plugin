# Rate & Recommend for Jellyfin

[![Latest release](https://img.shields.io/github/v/release/snskArora/streaming_recommendation_plugin)](https://github.com/snskArora/streaming_recommendation_plugin/releases)
[![CI](https://github.com/snskArora/streaming_recommendation_plugin/actions/workflows/ci.yml/badge.svg)](https://github.com/snskArora/streaming_recommendation_plugin/actions/workflows/ci.yml)
[![Jellyfin 12.0+](https://img.shields.io/badge/Jellyfin-12.0%2B-00a4dc)](#requirements-and-compatibility)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

*[Leggi in italiano](README.it.md)*

Rate movies and series with four levels instead of the Favorites heart.
Take a short taste quiz, then get personal recommendations from what you liked **and** what you disliked.
Everything runs on your own server.

This is a fork of [Ratings & Recommendations](https://github.com/NotEnjoyingThis/jellyfin-plugin-ratings-recommendations) by NotEnjoyingThis, for Jellyfin 12 only. What the fork changed is listed in the [changelog](CHANGELOG.md).

**Contents:**
[At a glance](#at-a-glance) ·
[Quick start](#quick-start) ·
[How it works](#how-it-works) ·
[Requirements and compatibility](#requirements-and-compatibility) ·
[Installation](#installation) ·
[Home rows and the "For you" page](#home-rows-and-the-for-you-page) ·
[Personal "More like this"](#personal-more-like-this) ·
[Configuration](#configuration) ·
[Per-season ratings](#per-season-ratings) ·
[Privacy](#privacy) ·
[Backup and migration](#backup-and-migration) ·
[Uninstall](#uninstall) ·
[Troubleshooting](#troubleshooting) ·
[Support](#support) ·
[Contributing and building](#contributing-and-building) ·
[Credits](#credits) ·
[License and disclaimer](#license-and-disclaimer)

## At a glance

![Rate & Recommend: double thumbs-down, neutral face, thumbs-up and double thumbs-up](assets/logo.png)

The four icons are the four ratings: Dislike, Okay okay, Like and Super like.

## Quick start

1. Add the two repositories in **Dashboard → Plugins → Manage Repositories** (URLs in [Installation](#installation)).
2. Install **File Transformation** and **Rate & Recommend** from **Dashboard → Plugins → Available**.
3. Restart Jellyfin.
4. Open the plugin settings, tick your libraries under **Libraries** and save. Until one is ticked, nothing is recommended.
5. Reload the web client with **Ctrl+F5**. The taste quiz opens on the home screen: rate the titles you know.
6. Check the home screen and the **For you** page. Rate more from a title's page or from its poster.

## How it works

| Level | Value | What it means |
|---|---|---|
| Dislike | −3 | Show me less of this |
| Okay okay | +0.5 | Fine, nothing special |
| Like | +1 | I liked it |
| Super like | +3 | More like this, please |

- **Taste quiz.** On your first visit to the home screen the plugin shows titles from your library, one at a time. Rate the ones you know, or answer "Haven't seen it". It ends after 10 ratings, and "Done" closes it once your recommendations are ready. "Maybe later" postpones it (one reminder follows after 3 days). You can take it again from the "For you" page or the user menu; a title you rated is never asked again.
- **Rate on the item page or on a poster.** The selector replaces the heart on movie and series pages.
  On posters, hover and use the rating button that sits where the heart was; it opens the same four levels.
- **Colors.** A given rating is shown in its color: Dislike red, Okay okay yellow, Like blue, Super like pink.
  Rated posters carry a small colored badge, also on touch screens, where there is no hover.
- **Recommendations.** The plugin learns what you like from genres, directors, actors, writers, tags, studios, decades and
  collections. A negative rating counts as much as a positive one: it pushes similar titles down.
- **Explanations.** Each recommendation says why, for example "Because you loved *Alien*" or "Director: Ridley Scott".
- **Fewer than 5 ratings.** Recommendations lean on community ratings until you have rated 5 titles.
  The "For you" page tells you how many ratings are left.
- **"Watched, to rate".** This row lists what you watched but have not rated yet, newest first.
  It includes what you watched before installing the plugin.
- **Favorites.** A rating leaves your Favorites alone, except Dislike, which removes the heart.
  Super like can add the title to your Favorites if you turn that on in the settings.
  A heart set in a TV or mobile app counts as Super like (+3).
- **When it updates.** Recommendations are recomputed 30 seconds after a rating, at once when you finish the quiz, after you finish a movie or an episode, and every 6 hours.

The full design, with the formulas, is in [docs/DESIGN.md](docs/DESIGN.md).

## Requirements and compatibility

- **Jellyfin 12.0 or later.** Tested on 12.4. The original project also has a build for Jellyfin 10.11; this fork does not.
- **File Transformation** plugin, for everything the plugin adds to the web client (see [Installation](#installation)).

### What works where

| Feature | Web client | Official Android and iOS apps | TV and other native apps |
|---|---|---|---|
| Rating selector and badges | Yes (needs File Transformation) | Not verified. They show the web client, so it should work; without hover, rate from the title's page | No: they keep the heart, which counts as Super like |
| Taste quiz, home rows, "For you" page, "Similar, picked for you" | Yes | Not verified, as above | No |
| Personal "More like this" | Yes | Yes | Yes |

## Installation

| Plugin | Needed for | Repository |
|---|---|---|
| **Rate & Recommend** | Everything | This project |
| **File Transformation** | The rating selector, badges, the quiz, rows and the "For you" page in the web client | IAmParadox27 |
| **Home Screen Sections** (optional) | Home rows managed by Home Screen Sections | IAmParadox27 |
| **Plugin Pages** (optional) | The "Modular Home" settings page of Home Screen Sections | IAmParadox27 |

Repository URLs:

```
https://raw.githubusercontent.com/snskArora/streaming_recommendation_plugin/main/manifest.json
https://www.iamparadox.dev/jellyfin/plugins/manifest.json
```

The second repository belongs to another author, IAmParadox27. It is not part of this project.

Do not install this plugin next to the original Ratings & Recommendations: both use the same addresses and the same data folder.

1. Open **Dashboard → Plugins** and select **Manage Repositories**.
2. Select **+**, enter any name and the first URL above, then select **Add**. Repeat with the second URL.
3. Back in **Dashboard → Plugins**, select **Available**.
4. Open **File Transformation**, select **Install** and confirm the third-party plugin warning.
   Do the same for **Rate & Recommend**.
5. Restart Jellyfin: **Dashboard → Restart**, then confirm.
6. Reload the web client with **Ctrl+F5**.

Then open **Dashboard → Plugins → Rate & Recommend**.
The top of the page shows whether File Transformation and the other plugins were found.
Updates appear in **Dashboard → Plugins** like any other plugin.

Without File Transformation the recommendations, the API and the personal "More like this" still work.
The settings page then shows how to add the script by hand.

## Home rows and the "For you" page

The plugin adds two home rows: **Recommended for you** and **Watched, to rate**.
Without Home Screen Sections, the plugin script adds them at the top of the home screen. Nothing to set up.

After them come Continue Watching, Next Up and My Media, then your other rows. To keep your own order, turn this off under **Delivery**.

### With Home Screen Sections

This path comes from the original project and has not been tried in this fork.

Install **Home Screen Sections** and **Plugin Pages**. Then:

1. **Administrator:** open **Dashboard → Plugins → Home Screen Sections**.
   Turn on **Enabled by Default** to give every user the modular home. Save.
2. **Each user** (only if Enabled by Default is off, or to pick sections): open **Modular Home**.
   It is in the side menu (Legacy layout) or in the user menu at the top right (Modern layout).
   Tick **Enable "Modular Home"**. Under **Enabled Sections**, tick **Recommended for you** and **Watched, to rate**. Save.
3. Reload the web client with **Ctrl+F5**.

### Where to find "For you"

| Layout | Entry |
|---|---|
| Legacy (Settings → Display → Display mode "Desktop (Legacy)") | Side menu, under Home |
| Modern, wide window (the default) | Top bar, and the user menu |
| Modern, narrow window or phone | Side menu (☰), under Home |

The row titles open the page too. **Take the taste quiz** is at the top of the page and, in the Modern layout, in the user menu.

## Personal "More like this"

Jellyfin 12 can rank the "More like this" lists with each user's taste. These lists also appear in TV and mobile apps.

1. Open **Dashboard → Plugins → Rate & Recommend → Delivery**.
2. Tick the movie, show or mixed libraries you want. Save.

The plugin puts its provider first in the similar item providers of those libraries.
To go back to Jellyfin's lists, untick the library and save.

**Rule:** titles you rated Dislike are left out.
**Exception:** in a library with fewer titles than the list asks for, they come last instead.

Jellyfin's "Because you watched…" movie rows are not changed.

**Library editor checkbox.** In **Dashboard → Libraries**, a "Rate & Recommend" checkbox appears among the similar item providers.
It has no effect, and it may look unticked even when the provider is active.
This is how Jellyfin 12 treats every local provider, its own included. Use the ticks on the plugin page instead.

## Configuration

Open **Dashboard → Plugins → Rate & Recommend**.

- **Libraries:** the libraries the plugin works in. Titles from other libraries are never rated, recommended or listed,
  and keep the Favorites heart. With nothing ticked, nothing is recommended.
- **Taste quiz:** switch it on, how long it is, the reminder delay and how titles are chosen. On by default; it starts once libraries are ticked.
- **Ratings:** names and values of the 4 levels, the Favorites behavior, implicit signals and the TV series rating mode.
- **Delivery:** home rows, row sizes, the home screen order, the "For you" menu entry and the personal "More like this" provider.
- **Engine:** how much each kind of feature counts, and the three settings below. Changes apply at the next
  recomputation.
- **Tools:** import Favorites as Super like, export or import ratings as CSV, recompute now and preview a user's
  recommendations.

| Setting | Help text on the settings page |
|---|---|
| k (smoothing) | Keeps one rating from deciding a whole genre, actor or director. Higher: each feature needs more ratings to count. Default 2. |
| Half-life in days | After this many days a rating counts half as much. 0: old ratings count as much as new ones. Default 365. |
| Diversity λ | 1: pure taste order. Lower: more variety among the first recommendations. Default 0.8. |

## Per-season ratings

TV series can be rated in 3 modes, under **Ratings → TV series rating mode**:

- **Whole series** (default): one rating per series.
- **Per season:** one rating per season. Use it when seasons differ a lot.
- **Both:** series and seasons can be rated.

Users can pick their own mode on the "For you" page, unless you turn that off.
Changing mode never deletes ratings. Unused ratings count again if you switch back.

The taste quiz always rates a series as a whole. In **Per season** mode such a rating is stored but not used, like any other whole-series rating, until the mode is switched.

**Check your metadata first.** Per-season modes need credits on each episode: directors, writers and guest stars.
Without them, they work almost like "Whole series".
Refresh your TV metadata from TMDb or TVDb before you switch.
The settings page shows how many seasons lack episode credits.

**Anthology series:** add the tag `anthology` (or `antologia`) to the series.
Recommendations then suggest the best matching season instead of season 1.

## Privacy

- The plugin makes **no network calls** and sends **no usage data**.
  When you check for updates, Jellyfin itself downloads the repository URLs.
- Ratings are stored on your server, one file per user:
  `<Jellyfin data>/plugins/configurations/Jellyfin.Plugin.RatingsRecs/ratings/<userId>.json`
  (in Docker usually `/config/plugins/configurations/…`).
  They are also copied onto Jellyfin's own rating, like and Favorites fields.
  The taste quiz keeps its progress in the same file.
- The taste quiz prefers titles that more users of your server have played. It uses the count only: nobody sees who played what.
- Each user sees only their own ratings and recommendations.
  Administrators can read, export, change and delete other users' ratings.
- Deleting a user in Jellyfin deletes their rating files.
- **Stop Jellyfin before you edit or restore these files by hand.** A running server overwrites them.

## Backup and migration

**Back up:** use one of these.

- Copy the `ratings/` folder above (all users). It holds everything: ratings, each user's series mode and quiz progress.
- Or open **Tools**, pick a user and select **Export CSV**. Repeat for each user. The CSV holds the ratings only.

**Restore or move to a new server:**

1. Install the plugin on the new server and tick its libraries.
2. Open **Tools**, pick the user and select **Import CSV**. Repeat for each user.

Titles are matched by their ids, then by IMDb, TMDb or TVDb id, then by name and year; only titles in the ticked libraries can be matched. After a CSV restore the taste quiz is offered again, and only asks about titles without a rating.

The import writes Jellyfin's rating, like and Favorites fields too, with the same rules as rating on the item page.
Jellyfin recommends removing third-party plugins before a major upgrade: export first.

## Uninstall

1. Open **Dashboard → Plugins → Rate & Recommend** and select **Uninstall**.
2. Restart Jellyfin.
3. Reload the web client with **Ctrl+F5**.

The provider name stays in the library settings. Jellyfin ignores it once the plugin is gone.

**What stays by design:** the copies of your ratings on Jellyfin's rating, like and Favorites fields,
and the rating files.

**Remove everything:** after step 2, delete the folder
`plugins/configurations/Jellyfin.Plugin.RatingsRecs/` and the file `Jellyfin.Plugin.RatingsRecs.xml` next to it.

## Troubleshooting

**The rating selector does not appear.**
Check that File Transformation is installed and active, then reload with **Ctrl+F5**.
The settings page shows the state of every integration.
Titles outside the libraries ticked under **Libraries** keep the Favorites heart on purpose.

**The taste quiz does not open.**
It needs at least one ticked library. It then opens by itself on the home screen, on every visit, until the user finishes it or chooses "Maybe later". After "Maybe later" it comes back once, 3 days later. A user who finished it, or chose "Maybe later" twice, is not asked again: use **Take the taste quiz** on the "For you" page.

**"Modular Home" or another Plugin Pages entry shows "Page not found".**
Your browser kept an old copy of Jellyfin's web files. Clear the cache once Jellyfin has fully started:

- **Chrome / Edge:** press **F12**, right-click the reload button, select **Empty cache and hard reload**.
- **Firefox:** press **Ctrl+Shift+Del**, tick **Cache** only, select **Clear now**, then reload.

Avoid opening the web client in the first seconds after Jellyfin starts. The cause is described in
[docs/NOTES.md](docs/NOTES.md#pagina-non-trovata-dopo-un-riavvio).

**The settings page looks old or shows untranslated keys.** Reload the dashboard with **Ctrl+F5**.

**Recommendations look generic.** Rate at least 5 titles. Check that your library metadata has genres and people.

### What to attach to a bug report

- **Server log:** **Dashboard → Logs**. Plugin lines start with `Rate & Recommend:`.
- **Browser console:** press **F12**, open **Console**. Plugin lines start with `[RatingsRecs]`.
- **Versions:** Jellyfin, the plugin, File Transformation and Home Screen Sections, if installed.
- **Web layout:** Legacy or Modern, and the browser.
- **Settings page:** a screenshot of the status block at the top.

## Support

- **Bugs:** [open an issue](https://github.com/snskArora/streaming_recommendation_plugin/issues/new/choose).
- **Questions and ideas:** [Discussions](https://github.com/snskArora/streaming_recommendation_plugin/discussions).
- **Security problems:** report them privately, as described in [SECURITY.md](SECURITY.md).

## Contributing and building

Contributions are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first.
It covers the build, the tests, the Docker test servers and the release process.

```bash
dotnet test Jellyfin.Plugin.RatingsRecommendations.sln -c Release
./build.sh
```

The zip is written to `artifacts/`. Building needs the .NET SDK 10 (the version in `global.json`).

## Credits

- [Ratings & Recommendations](https://github.com/NotEnjoyingThis/jellyfin-plugin-ratings-recommendations) by NotEnjoyingThis: the project this fork starts from (version 1.0.3), under the same GPL-3.0 license.
- [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation),
  [Home Screen Sections](https://github.com/IAmParadox27/jellyfin-plugin-home-sections) and
  [Plugin Pages](https://github.com/IAmParadox27/jellyfin-plugin-pages) by IAmParadox27.
- The official [Jellyfin plugin template](https://github.com/jellyfin/jellyfin-plugin-template).

## License and disclaimer

[GPL-3.0](LICENSE). This software comes with no warranty.

This project is not affiliated with or endorsed by the Jellyfin project.

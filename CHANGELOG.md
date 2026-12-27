# Changelog

From version 1.1.0 the release notes are written automatically from the commit history when a version is released:
see [Releases](https://github.com/snskArora/streaming_recommendation_plugin/releases). The same text is the `changelog`
of the plugin catalog. Nothing is added to this file by hand any more.

Below: a summary of what the fork changed for 1.1.0, then the history of the original project up to 1.0.3
([Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format, plugin version `X.Y.Z.0`).

## Fork summary for 1.1.0


### Added
- Taste quiz (on by default, starts once libraries are ticked; Settings → Taste quiz). On their first visit to the home screen each user is shown titles
  from the ticked libraries, one at a time, and rates the ones they know: Dislike, Okay okay, Like, Super like or
  "Haven't seen it". It ends after 10 ratings or 30 titles ("Keep going" continues to 40) and can be closed with
  "Done" any time after the 10th rating. Every answer is saved at once and a rated title is never asked again. When
  you finish, a progress bar shows your recommendations being personalized and the quiz closes by itself. "Maybe later" postpones it; one reminder follows
  after 3 days. It can be retaken from the "For you" page and the user menu; a retake only asks unrated titles.
  Titles come from your own library only: nothing is fetched from outside.
- Settings → Libraries: tick the libraries the plugin works in. Recommendations, "More like this", "Watched, to rate"
  and the rating selector only use titles from those libraries; everywhere else the Favorites heart stays.
  **After installing or updating, tick your libraries: until one is ticked, nothing is recommended.**

- Home screen order: the plugin's rows first, then Continue Watching, Next Up and My Media, then your other rows.
  Can be turned off under Settings → Delivery.
- Rate from a poster: on hover, the heart's place holds a rating button that opens the four levels.
- Ratings have colors: Dislike red, Okay okay yellow, Like blue, Super like pink (rating button, chosen level, poster badge).

### Fixed
- Home rows ("Recommended for you", "Watched, to rate") are now built like Jellyfin's own rows: same width and poster
  size, arrow buttons to scroll, and the hover buttons (play, mark played, rate, menu) on every poster.
  The "Similar, picked for you" row and the "For you" page use the same posters.
- Jellyfin 12.4 posters drawn by the newer web components kept their heart; it is now replaced like on the others.
- One part of the web script failing on a page no longer stops the others (home rows, item page, posters).

### Changed
- The plugin is now called Rate & Recommend. It is a separate plugin with its own id: do not install it next to the original Ratings & Recommendations.
- One build only, for Jellyfin 12.0 or later. The Jellyfin 10.11 build of the original project is gone.
- The four ratings are now called Dislike, Okay okay, Like and Super like (English). Italian names are unchanged.
- Okay okay counts as mildly positive (+0.5 instead of −1). Titles rated Okay okay are no longer left out of
  "More like this", and the rating no longer removes the heart. It has a neutral face icon instead of a thumbs-down.
- Super like no longer adds the title to Favorites by default. You can turn this back on in the settings.
- Watching a title to the end without rating it counts less (+0.2 instead of +0.5).
- These are new defaults: a server that already saved the plugin settings keeps its values.

### For developers
- CI and release workflows run on Node 26.

## [1.0.3] - 2026-12-03

### Changed
- Settings page: help texts under "k (smoothing)", "Half-life in days" and "Diversity λ".
- Settings page: the Jellyfin 12 "More like this" text now matches what the plugin does. The provider stays in the
  other libraries but returns nothing there.
- Wording: "Favorites" instead of "Favourites", as in Jellyfin.

## [1.0.2] - 2026-12-02

### Fixed
- A heart you set again in another app, after a +3 had set it, now stays when you lower or remove the +3.
- CSV import and "copy to seasons" now handle the Favorites heart like a rating given on the item page.
- Deleting a user while one of their ratings was being saved could leave their rating file behind.

### For developers
- `GET /RatingsRecs/Ratings?itemIds=` accepts at most 200 ids and answers `400` above that, instead of
  `414 URI Too Long`.
- The release workflow also runs the web client tests.

## [1.0.1] - 2026-12-02

### Security
- CSV import and export ignore titles you cannot see (library access and parental control).
- Home Screen Sections rows show only your own recommendations, also with Home Screen Sections older than 3.0.3.0.
- CSV export writes titles that start with `=`, `+`, `-` or `@` as plain text, so spreadsheets do not run them.
- An item description can no longer change the plugin's buttons or requests in the web client.
- Jellyfin 10.11 suggestions are no longer cached by the browser; user names are no longer logged at every
  recomputation.

### Fixed
- A failure in File Transformation, Home Screen Sections or Plugin Pages no longer stops Jellyfin.
  The plugin switches that part off and the settings page shows it.
- Rating files are saved safely: a backup is kept and used if a file is damaged.
- Removing or lowering an Amazing rating removes the heart it had set. A heart you had before stays.
- "Both" series mode no longer turns a watched series into ratings of its seasons.
- Recommendations: "Because you liked X" only names titles you rated; movies you already started are not recommended.
- Jellyfin 12 "More like this": the plugin keeps its place in the library settings and shows where it is not first.
- Jellyfin 10.11 suggestions: they respect the requested media type and switch off on an unexpected answer.
- Turning the plugin off on the settings page stops everything it does.
- CSV import reads semicolon-separated files, reports unclosed quotes and stops at 20,000 rows.
- The rating popup works better with the keyboard and with screen readers; it closes when you leave the page.
- Ratings changed on another device show up at the next visit.

### Changed
- Recommendations are recomputed only when you finish a movie or an episode, or when an engine setting changes.
- Recomputation is faster, especially on Jellyfin 10.11 and with many TV episodes.
- The README explains where the ratings are stored, how to export them and how to remove the plugin.

### For developers
- The release workflow builds and publishes in separate jobs with the least permissions, and pins its actions.
- CI pins the .NET SDK, Node and the runner image, and runs the web client tests.

## [1.0.0] - 2026-11-11

First release. Requires Jellyfin 10.11.9+ or 12.0+.

### Added
- A 4-level rating instead of the Favorites heart in the web client: Hate it (−3), Watchable (−1), Good (+1) and
  Amazing (+3). You rate on the item page, in the Legacy and Modern layouts. Needs File Transformation.
- A small badge with your rating on the cards of rated titles.
- Ratings are copied onto Jellyfin's own rating, like and Favorites fields. A heart set in other apps counts as +3.
- Personal recommendations from what you liked and disliked, with a reason for each title.
- "Recommended for you" and "Watched, to rate" home rows, a "For you" page and a "Similar, picked for you" row.
- TV series can be rated as a whole, per season, or both.
- Jellyfin 12: the "More like this" lists, also in TV and mobile apps, follow each user's taste (per library).
- Jellyfin 10.11: optional personal suggestions for every app (off by default).
- Settings page in English and Italian, with tools to import Favorites, export and import ratings as CSV, recompute
  and preview recommendations.

### For developers
- REST API under `/RatingsRecs` (ratings, recommendations, "rate these", similar items, preferences, CSV).

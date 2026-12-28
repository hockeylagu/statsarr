# Changelog

All notable changes to Statsarr. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- **Matching** shows how far people got with each title, such as "1 of 10 · S01E02". Its details list every viewer, including whoever requested it.
- Filter for titles that were tried, then dropped.
- **List** filter on **Matching**, to pick a dashboard list such as "Suggested to delete" and combine it with other filters.
- Opening a row in **Cleanup** answers whether to delete the title: why, who watched it and what changes. **Mark for deletion** and **Keep** are there too. Every title has the same boxes and lines in the same place.
- **Stop monitoring** on the dashboard lists the shows whose next season Sonarr would still download, with a link to each one in Sonarr.

### Changed

- **Cleanup** has one row for each movie, also when you have it in several versions, such as 1080p and 4K. Opening it lists the versions, and each one can be marked on its own.
- **Cleanup** and the dashboard name movies by their title and year from Radarr, or else Plex, instead of the file name. Downloads that none of the services know get a title and quality read from their file name.
- Seasons that you have twice say so, such as "1080p + 4K".
- A movie only counts as tried, then dropped when it was stopped before 30%.
- Titles that still seed now show a score too, to see how much they are watched. They are still never suggested for deletion.
- A title that was tried, then dropped, scores like an unwatched one instead of a finished one, and its reason says so.
- A continuing show that nobody watches can be suggested for deletion once its next season is no longer monitored in Sonarr.
- Sorting **Matching** by priority uses the score and the space it frees, in the same order as the dashboard. The dashboard shows the start of each list.
- The progress of **Sync all** and of a file scan shows on every page, also when the schedule started it.
- Scanning a network share from Windows no longer opens every file, so it takes seconds instead of minutes.
- Names in **Matching** no longer show the same name again on hover.
- The details link to each app from its own section only.
- **Activity** on the dashboard lists the requests made, first those not fulfilled and why, such as "Declined". Its lists open in full.
- The dashboard cards say what each line is. Underlined names open a page, an arrow opens the list in place, and every count is the number of titles you find there.
- **Library gaps** on the dashboard is a slim card at the end of the page.
- The number of titles you kept is no longer on the dashboard. The **List** filter on **Matching** still has them.
- The two views of **Matching** have clearer names. **Cleanup**, before "Status", has one row for each show, because a show is deleted as a whole. **Matches**, before "Analysis", keeps one row for each season.
- A click anywhere on a row of **Matching** opens or closes it.
- Rows stay open when switching between the two views.
- Orange on **Matching** now means that only one app knows the title. The other match colours are gone.

### Fixed

- Marking one version of a movie for deletion no longer marks its other versions.
- The details panel, opened rows and tables fit on a phone.
- The tables fit the page when the window is narrower. Less important columns hide when there is no room for them.
- The details stay closed after a click beside them.
- The qBittorrent and Seer logos keep their colours when the navigation menu is closed.
- The search box, filters and buttons line up on every page.

## [0.1.3] - 2026-12-27

### Added

- Open a title in Plex, Radarr, Sonarr or qBittorrent from its page. **Matching** has open buttons on every title and in its details, which also cover Tautulli and Seer.
- **Web address** for each service in **Settings**, for links when Statsarr uses an address your browser can't open, such as a container name.

### Changed

- The details in **Matching** show the retention policy and the deletion score together, and list each match reason once.
- Shows that Sonarr lists as continuing or upcoming are no longer suggested for deletion, unless you mark them yourself.

### Fixed

- The log no longer shows warnings about HTTPS and database queries, or an error when Settings is closed.
- Searching **Matching** for a name that ends with a slash finds the title.

## [0.1.2] - 2026-12-27

### Changed

- **Sync all** also scans the files. The daily sync still leaves sleeping disks alone.
- Syncing Sonarr is much faster and only saves the episodes that changed.

### Fixed

- Opening a Settings tab directly no longer logs an error.
- The log no longer lists every request to a service.

## [0.1.1] - 2026-12-27

### Added

- Automatic sync every day and file scan every Sunday, both at 6:00. Change or turn off each one in **Settings → General**.
- **Should be hardlinked** in **Free up space**: videos stored twice on the same disk that could be one file.
- Release notes on GitHub for every version. The version in the sidebar links to them.

### Changed

- Page titles and their buttons are now in the top bar.
- Dashboard has the Statsarr icon in the sidebar.
- A sync or scan waits when another one is still running.

### Fixed

- The dashboard shows the disk of the root folder before any service is connected, not the container's own disk.
- Files starts at the root folder, without an empty folder above it.
- **Connect a service** stays on the dashboard until one is connected.
- A new installation no longer logs migration warnings.
- The browser tab shows the name of the current page.

## [0.1.0] - 2026-12-27

First public release.

### Added

- Dashboard with disk use, cleanup suggestions, library gaps and activity.
- Matching of Plex titles with Radarr, Sonarr and torrents, including cross-seeds and hardlinks.
- Docker image and Unraid template, with a database backup before each update that changes it.

[Unreleased]: https://github.com/hockeylagu/statsarr/compare/v0.1.3...HEAD
[0.1.3]: https://github.com/hockeylagu/statsarr/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/hockeylagu/statsarr/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/hockeylagu/statsarr/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/hockeylagu/statsarr/releases/tag/v0.1.0

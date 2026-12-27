# Changelog

All notable changes to Statsarr. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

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

# Statsarr

A dashboard for your media server. Statsarr brings Plex, Radarr, Sonarr, qBittorrent, Tautulli and Seer together, shows what uses your disk space, and suggests what you could remove.

**Statsarr never deletes or downloads media.** You mark a suggestion or keep it, and do any cleanup yourself.

## What it does

- **Storage:** shows disk use as a treemap, by service and title.
- **Suggestions:** scores titles by watch history, requests, age and seeding, with the reasons for each score.
- **Matching:** links each Plex title to its Radarr or Sonarr entry and its torrent, including cross-seeds and hardlinks.
- **Gaps:** lists downloads that aren't linked to anything, and titles Radarr and Sonarr don't manage.

Radarr, Sonarr and qBittorrent can each have several instances.

## Before you install

- **There is no login.** Anyone who can open Statsarr can use it and change its settings. Keep it on your home network, or behind a proxy that asks for a login.
- **Its database holds your service tokens, API keys and passwords, unencrypted.** Don't share `statsarr.db` or its backups.

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet run --project src/Statsarr --launch-profile http
```

Open http://localhost:5010, then:

1. In **Settings**, add your services and the root folder of your media and downloads.
2. On the **Dashboard**, select **Sync all**.
3. On **Files**, select **Scan now**. Statsarr needs it to find hardlinks and work out how much space a title would free.

The scan works best on the server that holds the files. Network shares don't report hardlink counts, so Statsarr can't see links outside the scanned folder.

A Docker image for Unraid is planned.

## Configuration

Your services are set up in the app. The suggestion rules can be changed in `src/Statsarr/appsettings.json`:

```json
{
  "Deletion": {
    "AddedGraceDays": 45,
    "RecentWatchProtectionDays": 60,
    "KeepTorrentLabels": ["my-label"]
  }
}
```

Torrents with a label in `KeepTorrentLabels` are kept even when stopped. Your labels are added to the defaults: `lts`, `upload` and `to-reupload`. All the options are in [DeletionRuleOptions.cs](src/Statsarr/Models/DeletionRuleOptions.cs).

## Tests

```
dotnet test
```

## License

[MIT](LICENSE)

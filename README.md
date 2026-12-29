<img src="src/Statsarr/wwwroot/icon.svg" alt="" width="72">

# Statsarr

A dashboard for your media server. Statsarr brings Plex, Radarr, Sonarr, qBittorrent, Tautulli and Seer together, shows what uses your disk space, and suggests what you could remove.

**Statsarr never deletes or downloads media.** You mark a suggestion or keep it, and do any cleanup yourself. It changes only two things in your apps, and only when you select the button for it: what Radarr and Sonarr monitor, and the trash of Plex, which lists files that are already gone.

## What it does

- **Storage:** shows disk use as a treemap, by service and title.
- **Suggestions:** scores titles by watch history, requests, age and seeding, with the reasons for each score.
- **Missing hardlinks:** finds videos stored twice on the same disk that could be one file. Statsarr never changes your files.
- **Library:** suggests what to delete in **Cleanup**, and in **Matches** links each Plex title to its Radarr or Sonarr entry and its torrent, including cross-seeds and hardlinks.
- **Gaps:** lists downloads that aren't linked to anything, and titles Radarr and Sonarr don't manage.

Radarr, Sonarr and qBittorrent can each have several instances.

## Before you install

- **There is no login.** Anyone who can open Statsarr can use it, change its settings and change what Radarr and Sonarr monitor. Keep it on your home network, or behind a proxy that asks for a login.
- **Its database holds your service tokens, API keys and passwords, unencrypted.** Don't share `statsarr.db` or its backups.

## Install on Unraid

1. In the Unraid terminal, download the template:

   ```
   wget -P /boot/config/plugins/dockerMan/templates-user https://raw.githubusercontent.com/hockeylagu/statsarr/main/unraid/my-statsarr.xml
   ```

2. In the **Docker** tab, select **Add Container** and choose **statsarr** under **Template**.
3. Check that **Data** is the folder that holds both your media and your downloads, then select **Apply**.

To update, select **Update** in the Docker tab. [CHANGELOG.md](CHANGELOG.md) lists what changed in each version.

## Install with Docker

```
docker run -d --name statsarr \
  --user 99:100 \
  -p 8282:8080 \
  -e TZ=America/Toronto \
  -v /path/to/config:/config \
  -v /path/to/data:/data:ro \
  ghcr.io/hockeylagu/statsarr:latest
```

- **`--user`** must be able to write to the config folder and read the data folder. `99:100` is Unraid's default. Create the config folder first and give it that owner, because Docker creates missing folders as root.
- **`/config`** holds the database, its backups, the logs and the session keys. Keep it between updates.
- **`/data`** holds both media and downloads. Mount them as one folder, or Statsarr can't match hardlinks between them. Read-only is enough.

## First start

Open `http://your-server:8282`, then:

1. In **Settings**, add your services and set the root folder to `/data`.
2. On the **Dashboard**, select **Sync all**. It syncs your services and scans your files, which Statsarr needs to find hardlinks and work out how much space a title would free.

## Links to your apps

Titles have a link that opens them in their own app. When you connect a service by its container name, such as `http://radarr:7878`, your browser can't open that address. Fill in **Web address** for that service in **Settings**, for example `http://your-server:7878`. Links to Plex and Sonarr titles appear after the next sync.

qBittorrent opens the torrent itself only with VueTorrent.

## Automatic scan and sync

Statsarr syncs every service each day at 6:00, and scans your files every Sunday at 6:00. Each has its own cron expression in **Settings → General**; leave one empty to turn it off. Times use the container's `TZ`.

| Schedule | Runs |
|---|---|
| `0 6 * * *` | Every day at 6:00 |
| `0 */6 * * *` | Every 6 hours |
| `0 6 * * 0` | Every Sunday at 6:00 |

Statsarr also syncs when you open it and the data is more than 5 minutes old, and every 5 minutes while the dashboard is in view. This quick sync reads only what changed.

A sync only calls the services. A scan reads every folder, which can wake sleeping disks. On Unraid, the Dynamix Cache Directories plugin can avoid most of that by keeping folder listings in memory.

## Go back to an earlier version

When an update changes the database, Statsarr first saves a copy in `/config/backups` and keeps the last five. To go back:

1. Stop the container.
2. Replace `/config/statsarr.db` with the backup, and delete `statsarr.db-wal` and `statsarr.db-shm` if they are there.
3. Start the earlier version, for example `ghcr.io/hockeylagu/statsarr:0.1.0`.

## Configuration

Your services are set up in the app. You can change the suggestion rules with environment variables on the container:

```
Deletion__AddedGraceDays=45
Deletion__RecentWatchProtectionDays=60
Deletion__KeepTorrentLabels__0=my-label
```

When you run from source, you can use `src/Statsarr/appsettings.json` instead:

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

## Development

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet watch --project src/Statsarr run --launch-profile http
dotnet test
```

The app opens on http://localhost:5010 and keeps its database in `src/Statsarr`. If you scan over a network share, Statsarr can't see hardlinks outside the scanned folder.

To release a version:

1. Add its changes to `CHANGELOG.md` under **Unreleased** as you make them.
2. Rename **Unreleased** to the version and date, add a new empty **Unreleased** above it, and update the links at the bottom.
3. Set the same version in `Statsarr.csproj`, then commit.
4. Push a tag such as `v0.1.1`.

The tag runs the tests, publishes the image and creates the GitHub release with those notes. It stops if the changelog doesn't have the version.

## License

[MIT](LICENSE)

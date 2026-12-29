<img src="src/Statsarr/wwwroot/icon.svg" alt="" width="72">

# Statsarr

A dashboard for your media server. Statsarr brings Plex, Radarr, Sonarr, qBittorrent, Tautulli and Seer together, shows what uses your disk space, suggests what you could remove, and lists what needs your attention.

**Statsarr never deletes or downloads media.** You mark a suggestion or keep it, and do any cleanup yourself. It changes only two things in your apps, and only when you select the button for it:

- what Radarr and Sonarr monitor
- the trash of Plex, where Plex keeps the entries of files it can't find

## What it does

**Dashboard**

- **Storage:** what movies, shows and other downloads use on your disks, with the largest titles.
- **Free up space:** the best titles to delete, with a score and the main reason. It also lists files stored twice on the same disk that could be one hardlink.
- **Next seasons:** shows whose latest season nobody finished, so you can stop the next one. It also finds shows you did watch whose next season isn't monitored, and shows that Seer can't request.
- **Activity:** what was added, watched and requested. What needs you comes first:
  - requests to approve and requests that failed, with a link to Seer
  - released movies and aired episodes that have no file
  - files that are gone from the disk but still in Plex, with **Empty Plex trash**
- **Library gaps:** downloads that aren't in your library, and titles that Radarr and Sonarr don't manage.

**Library**

- **Cleanup** answers **Delete it?** for each title, from its watch history, requests, age and seeding. Open a title to see why, who watched it and what deleting it would free.
- Mark titles for deletion or keep them, one by one or several at once, with **Undo**. **Where to delete** then links to each app that has the title.
- **Matches** links each Plex title to its Radarr or Sonarr entry, its request and its torrents, including cross-seeds and hardlinks. **Fix match** corrects one.

Plex, Radarr, Sonarr and qBittorrent also have their own page with what was synced, and **Files** shows the scanned folders.

Radarr, Sonarr and qBittorrent can each have several instances.

## Before you install

- **There is no login.** Anyone who can open Statsarr can use it, change its settings, change what Radarr and Sonarr monitor, and empty the trash of Plex. Keep it on your home network, or behind a proxy that asks for a login.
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
2. On the **Dashboard**, select **Sync all**. It syncs your services and scans your files, which Statsarr needs to find hardlinks, notice files that are gone, and work out how much space a title would free.

If the names in Seer and Tautulli differ, link them in **Settings → Users**, so Statsarr knows whether people watched what they asked for.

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

Statsarr also syncs when you open it and the data is more than 5 minutes old, and every 5 minutes while the dashboard is in view. This quick sync reads only what changed. When the last full sync is more than 36 hours old, opening Statsarr runs a full one instead.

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

<img src="src/Statsarr/wwwroot/icon.svg" alt="" width="72">

# Statsarr

A dashboard for your media server. Statsarr brings Plex, Radarr, Sonarr, qBittorrent, Tautulli and Seer together, shows what uses your disk space, suggests what you could remove, and lists what needs your attention.

**Statsarr only deletes what you choose and confirm.** It never deletes on its own, and it downloads nothing. It changes these things in your apps, and only when you select the button for it:

- titles you delete, through Radarr, Sonarr and qBittorrent
- video files that none of your apps know, and files in a recycle bin, which you can delete
- copies of the same video, which you can replace with a hardlink
- what Radarr and Sonarr monitor
- the trash of Plex, where Plex keeps the entries of files it can't find

## What it does

**Dashboard**

- **Needs attention:** a disk that is almost full, or a service that has a problem.
- **Storage:** what movies, shows and other downloads use on your disks, with the largest titles and how the space changed.
- **Free up space:** the best titles to delete, with a score and the main reason. It also lists:
  - copies of the same file that could be one hardlink
  - video files that none of your apps know
  - what waits in a recycle bin
- **Next seasons:** shows whose latest season nobody finished, so you can stop the next one. It also lists:
  - shows you did watch whose next season isn't monitored
  - shows that ended and are all downloaded, so Sonarr can stop looking for better files
  - shows that can't be requested in Seer
- **Activity:** your most recent downloads and why each was downloaded, and what was watched, requested and cleaned up, with the space that freed. What needs you comes first:
  - requests to approve and requests that failed, with a link to Seer
  - released movies and aired episodes that have no file
  - files that are gone from the disk but still in Plex, with **Empty Plex trash**
  - titles that have another TMDB or TVDB ID in Plex than in Radarr or Sonarr, with links to both and to Plex, where you fix the match
- **Library gaps:** downloads that aren't in your library, titles that Radarr or Sonarr has but Plex doesn't, and titles in Plex that they don't manage or that have no torrent.

**Library**

- **Cleanup** answers **Delete it?** for each title, from its watch history, requests, age and seeding. Open a title to see why, who watched it, and what deleting it would free. The list says when a title last got a file and why it replaced another one, and **All details** where its files came from.
- Mark titles for deletion or keep them, one by one or several at once, with **Undo**. **Delete** then lists each app that has the title. Choose where to delete it, tick **Delete for good**, and Statsarr deletes it and checks that it is gone. Torrents that still seed are left out unless you choose them. This can't be undone.
- **Matches** links each Plex title to its Radarr or Sonarr entry, its request and its torrents, including cross-seeds and hardlinks. **Fix match** corrects one.

**Files** shows the scanned folders, with the apps that use each file and a link to its title, and **Logs** what Statsarr did.

Radarr, Sonarr and qBittorrent can each have several instances.

## Before you install

- **There is no login.** Anyone who can open Statsarr can use it, change its settings, delete titles and files, change what Radarr and Sonarr monitor, and empty the trash of Plex. Keep it on your home network, or behind a proxy that asks for a login.
- **Set the allowed hosts.** Statsarr then only answers at the addresses you list, which stops a website you visit from reaching it through your browser with a name of its own. It is not a login: people on your network can still open it.
- **Its database holds your service tokens, API keys and passwords, unencrypted.** Don't share `statsarr.db` or its backups.

## Install on Unraid

1. In the Unraid terminal, download the template:

   ```
   wget -P /boot/config/plugins/dockerMan/templates-user https://raw.githubusercontent.com/hockeylagu/statsarr/main/unraid/my-statsarr.xml
   ```

2. In the **Docker** tab, select **Add Container** and choose **statsarr** under **Template**.
3. Check that **Data** is the folder that holds both your media and your downloads, fill in **Allowed hosts** with the addresses you open Statsarr with, then select **Apply**.

To update, select **Update** in the Docker tab. [CHANGELOG.md](CHANGELOG.md) lists what changed in each version.

## Install with Docker

```
docker run -d --name statsarr \
  --user 99:100 \
  -p 8282:8080 \
  -e TZ=America/Toronto \
  -e "AllowedHosts=192.168.1.10;tower.local" \
  -v /path/to/config:/config \
  -v /path/to/data:/data:ro \
  ghcr.io/hockeylagu/statsarr:latest
```

- **`--user`** must be able to write to the config folder and read the data folder. `99:100` is Unraid's default. Create the config folder first and give it that owner, because Docker creates missing folders as root.
- **`AllowedHosts`** lists every address you open Statsarr with, without `http://` or the port, separated by `;` and without spaces. Behind a proxy, add its name too. Other addresses get **Bad Request**. Leave it out to allow every address.
- **`/config`** holds the database, its backups, the logs and the session keys. Keep it between updates.
- **`/data`** holds both media and downloads. Mount them as one folder, or Statsarr can't match hardlinks between them. Read-only is enough for everything except replacing copies with hardlinks, and deleting files that no app knows or that are in a recycle bin. For those, remove `:ro`, and make sure that `--user` may change the files.

## First start

Open `http://your-server:8282`, then:

1. In **Settings**, set the root folder to `/data` and add your services. Plex asks you to sign in, qBittorrent uses its username and password, and the others need their API key.
2. On the **Dashboard**, select **Sync all**. It syncs your services and scans your files, which Statsarr needs to find hardlinks, notice files that are gone, and work out how much space a title would free.

An app can have another name for a folder than Statsarr, such as `/downloads` instead of `/data/downloads`. Statsarr works that out from the files after a scan, so there is nothing to set.

If the names in Seer and Tautulli differ, link them in **Settings → Users**, so Statsarr knows whether people watched what they asked for.

## Links to your apps

Titles have a link that opens them in their own app. When you connect a service by its container name, such as `http://radarr:7878`, your browser can't open that address. Fill in **Address for links** for that service in **Settings**, for example `http://your-server:7878`. Links to Plex and Sonarr titles appear after the next sync.

qBittorrent opens the torrent itself only with VueTorrent.

## Automatic scan and sync

Statsarr syncs every service each day at 6:00, and scans all your files once a week, from Sunday at 6:00. Each has its own cron expression in **Settings → General**; leave one empty to turn it off. Times use the container's `TZ`.

| Schedule | Runs |
|---|---|
| `0 6 * * *` | Every day at 6:00 |
| `0 */6 * * *` | Every 6 hours |
| `0 6 * * 0` | Every Sunday at 6:00 |

Statsarr also syncs when you open it and the data is more than 5 minutes old, and every 5 minutes while the dashboard is in view. This quick sync reads only what changed. When the last full sync is more than 36 hours old, opening Statsarr runs a full one instead.

### Sleeping disks

A sync only calls the services, so it leaves sleeping disks alone. Between scans, Statsarr follows the changes in the root folder and reads only the files that changed.

- After a restart or an update, it compares the names of the files with the ones it knows. When it was off for more than 6 hours, it scans everything again.
- The weekly scan waits up to a day, until Radarr has refreshed its movies and looked in their folders, or for the nightly maintenance of Plex when Radarr doesn't do that. The disks are awake then.
- **Sync all** scans your files only when their changes can't be followed, such as on a network share from Windows. **Scan now** in **Settings → General** always scans.
- Changes made outside of the mounted folder, such as directly on `/mnt/disk1` when you mounted `/mnt/user/data`, show up after the weekly scan.

On Unraid, the Dynamix Cache Directories plugin keeps folder listings in memory, so a scan wakes fewer disks.

## Go back to an earlier version

When an update changes the database, Statsarr first saves a copy in `/config/backups` and keeps the last five. To go back:

1. Stop the container.
2. Replace `/config/statsarr.db` with the backup, and delete `statsarr.db-wal` and `statsarr.db-shm` if they are there.
3. Start the version you had before the update, for example `ghcr.io/hockeylagu/statsarr:0.5.0`.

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

- **`AddedGraceDays`**: a title added in the last 45 days isn't suggested.
- **`RecentWatchProtectionDays`**: neither is one that someone finished in the last 60 days.
- **`KeepTorrentLabels`**: torrents with one of these tags or categories are kept, even when stopped. Your labels are added to the defaults: `lts`, `upload` and `to-reupload`.

The examples show the default number of days. All the options are in [DeletionRuleOptions.cs](src/Statsarr/Models/DeletionRuleOptions.cs).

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
3. Set the same version in `src/Statsarr/Statsarr.csproj`, then commit.
4. Push the commit with a tag such as `v0.5.1`.

The tag runs the tests, publishes the image and creates the GitHub release with those notes. It stops if the changelog doesn't have the version.

## License

[MIT](LICENSE)

# Changelog

All notable changes to Statsarr. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- The **Details** of **Activity** list your most recent downloads and why each was downloaded: new, better quality, season pack, repack or better release. They also say when a download was added by hand. **See all in Library** opens the **Library** with the newest downloads first.
- **Replaced** counts the movies and episodes that Radarr and Sonarr swapped for a better or repaired file.
- The details of a title in **Library** say why its files were downloaded and when, how they were chosen (automatic, searched or picked by hand) and the indexer or the qBittorrent they came from. For a season they say which episodes. A file that the history has no download of says when it was added.
- The details of a title list all of its torrents, not only the first. Each says its tracker, state, ratio, upload and when it was added, and cross-seeds are named by what differs, such as their tracker.
- A show with several seasons has **All details** too, with the size, torrents, requests and downloads of the whole show. **More** lists the files of each season.
- **File** in the details of a title says whether its files are hardlinked to their download, and for a season which episodes are not.
- For a season, the details list every episode with its title, air date and size, not only the first.
- The details of a title say when it was requested, for which seasons, and whether the request is pending, declined or failed.
- The watch history of a title says how long each play took. A phone leaves it out.
- The details of a title say when Plex has another TMDB or TVDB ID than Radarr or Sonarr. Such a title isn't suggested for deletion.
- **Activity** lists those titles under **Different IDs in Plex**, with a link to each ID and to Plex, where you fix the match. **Filters** in **Library** has the same list.
- **Library** sorts on what was downloaded last, such as a new episode or a better file: with one click on **Updated**, which replaces **Added**, or on a phone with **Recently updated**. An icon beside the date says why a file was replaced, and a phone says it in words.
- A file that is **Not on disk, still in Plex** says when it was replaced.
- **Files no app knows** also lists second copies that only Plex knows, and says which file each is a copy of. Radarr or Sonarr has to manage the other copy, in the same quality, and a copy with a torrent or a hardlink is never listed.

### Changed

- The details of a title no longer have a table for each app. **Watched by**, **File**, **Torrents** and **Downloaded** show what matters, and **More** has the rest. The logos of the apps are beside their names.
- **Downloaded** says whether Radarr or Sonarr monitors the title, and which one, with a link to it. **More** has the name of the release, and whether the show has ended.
- **How it was matched** says how certain the match is. **More** has what linked the apps, and the TMDB, TVDB and IMDb IDs, each with a link to its page. It is open in **Matches** and closed in **Cleanup**.
- One button at the top of the details opens the title in its apps. The name of a movie there has its year.
- **Added to Plex** is now **New downloads**. It counts from Radarr and Sonarr, like the list. That list takes the place of **Recently added**.
- The watch history of a title no longer says since when Tautulli has plays.
- A title that someone watched to the end gets no points for that in the first six months after the last time. Before, they started at once. Titles that nobody finished score as before.
- A download that only seeds, while your library has another copy, comes first among what still seeds, and **Frees** says how much space it takes. It still isn't suggested. This leaves out downloads with a label to keep them, and those that would free no space.

### Fixed

- The details of a torrent say when it was added and completed as a date, not as a number of seconds, and when its tracker reports an error.

## [0.6.2] - 2026-12-31

### Changed

- In **Activity**, a title that you cleaned up is no longer listed under **Removed** too.
- When you come back to a page, such as on a phone, it reconnects sooner. **Connection lost** no longer counts down, because it tries every second.

## [0.6.1] - 2026-12-31

### Fixed

- The delete dialog no longer jumps or flickers when you open a folder in its list of files. The names that the apps use for a folder are now in the opened folder, so a phone shows them too.
- A click or tap anywhere on a line with an arrow opens it, not only on its name.
- On a phone, a tap on a button or a label no longer makes its tooltip flash. What only a tooltip said is now on the page: the other names of a disk, and that Sonarr waits for a later season.

## [0.6.0] - 2026-12-31

### Fixed

- Deleting a title asks qBittorrent first whether a torrent got a label to keep, such as `lts`, or started seeding since the last sync. If so, or if it can't be checked, nothing is deleted.
- When two qBittorrents share a file, it is not deleted if one of the torrents has to stay or could not be deleted.
- **Undo** and a change that fails no longer take back a choice that someone else made at the same time.
- A title that is kept with a reason that looks like a tag, such as "Radarr-1 tag 5", has its **Stop keeping** button again.

## [0.5.5] - 2026-12-31

### Changed

- Statsarr works out what each app calls its folders from the last file scan, so two apps can use one name for different folders. The delete dialog, the freed space and **Files** now look for the exact file instead of a similar path.
- **File** in **Cleanup** and **Fix match** show where a file really is on the disk, once for each name it has, with the apps that use that name. Point at a path, or tap it, to see what each app calls it. The delete dialog has this for its folders.
- The delete dialog opens faster.

### Removed

- The setting for a folder that Radarr or Sonarr has under another name. Statsarr finds that itself.
- The `Deletion__MinWatchPercentComplete` variable, which only changed the score. A movie or episode counts as watched from 80% everywhere.

### Fixed

- Deleting a torrent no longer leaves its files behind when another qBittorrent has a copy or hardlink of them in its own folder. When Statsarr can't tell whether both use the same file, the files still stay.
- The delete dialog says when the files of a torrent stay because a torrent of another title uses them. Before, it listed them as going.
- Deleting torrents in two qBittorrents at once no longer leaves a part of their files behind.
- The delete dialog no longer ticks a stopped torrent with a label to keep, such as `lts` or `upload`. It shows the label instead.
- A file that was just deleted is no longer offered for a hardlink or named as the copy of a missing file.
- When both qBittorrents have the same torrent and one has a tracker error, the title counts as seeding if the other still seeds.

## [0.5.4] - 2026-12-31

### Fixed

- The delete dialog shows the real folder of every file of a torrent, also when qBittorrent has that folder under another name.

## [0.5.3] - 2026-12-31

### Changed

- **Files** shows the icons of the apps that use each file. A file with several links has the apps of all of them, so a download shows whether it is in your library too.
- In **Files**, the button at the end of a file opens its title in **Library**.
- **Files** no longer slows down in large folders. It shows 100 items at a time, with **Show more** for the next ones.

## [0.5.2] - 2026-12-31

### Changed

- **Cleaned up** moved from **Free up space** to **Activity**. It has the titles and freed space of the chosen period, and its list is under **Details** with the others. A title whose files are still on disk stays on top, whatever the period.
- Marking, unmarking and keeping are about 20 times faster and use much less memory. Only the titles that a choice can change are calculated again, instead of the whole library.
- A title can be deleted right after it is marked.
- The dashboard loads **Files no app knows** and the recycle bin faster and with much less memory.
- In Library, **Recycle bin**, **Files no app knows** and **Copies that could be hardlinks** open faster, because only that list is loaded. The counts of suggested and marked titles only show above lists of titles.
- Opening a page no longer looks at the disk to see whether files can be changed. That happens once per start.
- Library loads about three times faster with a third of the memory. The files of a title load when you open it.
- The first start after this update calculates all suggestions again, from what is already synced. Marks and keeps stay as they are.

### Fixed

- The delete dialog opens at once. It only shows that it is loading when looking up where the title is takes a moment.
- **Delete** first looks whether something changed since the dialog was opened. When the title was unmarked, or another one that shares its torrent was kept, nothing is deleted and the dialog shows the new list.
- The delete dialog no longer has two lines above the files.
- When Statsarr was stopped during a sync, titles could stay out of date until the next change or full sync. They are now matched again after each start.

## [0.5.1] - 2026-12-30

### Changed

- While it deletes, the delete dialog shows a progress bar, the step it is at, and which app it is busy with.
- **Delete** asks everything in one view. Tick **Delete for good** below the list, and **Delete** works. The button no longer moves.
- Replacing copies with hardlinks, and deleting from **Files no app knows** and **Recycle bin**, keep their dialog open with a progress bar, and then say how it went. Closing the dialog does not stop the work. Deleting these files also asks to tick **Delete for good**.
- **Recycle bin** says how long ago each file was put there. Files that are in it already show that after the next file scan.
- **Cleaned up** and **Activity** say how long ago, such as "3 days ago", instead of the date. In **Activity**, the exact date is in the tooltip.
- **Next seasons** lists the show whose next season airs first at the top, and says when that is, so you can stop it in time. The size is now that of an average season, which is about what the next one would take, instead of the whole show.
- **Connection lost** keeps its spinner between attempts, and only counts down to the next one when the server has not answered for about 30 seconds.

### Fixed

- **Free up space** no longer starts at the full width of the dashboard and then shrinks when **Next seasons** is loaded.
- The message with **Undo** after you unlink a user closes by itself after 10 seconds.
- On a phone, the details of a match have the same labels as on a large screen.

## [0.5.0] - 2026-12-30

### Added

- **Delete** removes a title that you marked, without opening the other apps. It lists every place that has the title, in Radarr, Sonarr and qBittorrent. You choose the places and confirm, and Statsarr then checks that the files are gone. Nothing is deleted without that, and it can't be undone.
  - Torrents that still seed are left out unless you choose them. The files of a torrent stay when another torrent uses them too, also one in another qBittorrent. A torrent that holds other titles is left out as well.
  - One version of a movie, or one season, goes without the rest, and is no longer monitored.
  - Nothing is deleted when the files in Radarr or Sonarr changed after the last sync.
- **Copies that could be hardlinks** has a button that replaces a copy with a hardlink. Statsarr first compares both files completely. Every path stays, and the space of the copy is freed.
- **Files no app knows** on the dashboard lists videos that Plex, Radarr, Sonarr and qBittorrent don't use, with their folder, and can delete them after you confirm. Upload folders and the folders of titles, which can hold extras, are left out. **Keep** takes a file off the list, and **Files no app knows** in Library still shows it, with **Stop keeping**.
- **Recycle bin** on the dashboard shows what waits there, and can delete it before the bin empties itself.
- The **List** filter in Library has the lists of the dashboard that it did not have, also those with files.
- Hardlinks and deleting files need **Data** to be Read/Write in Docker. Read-only stays the default, and then the files are only listed.
- **Allowed hosts** in the Unraid template limits the addresses that Statsarr answers at. It is empty at first, which allows every address. With Docker, set `AllowedHosts`.
- **Cleaned up** no longer needs a file scan. A deleted torrent counts right away, and what Radarr or Sonarr deleted within a few minutes. On a network share, that last part still waits for a scan. Files that Radarr or Sonarr moved to a recycle bin still count as on the disk.
- Statsarr follows the changes in the root folder. A file that is added, moved, hardlinked or deleted shows up within a few minutes, without a scan. After a restart or an update it only looks for what changed meanwhile, and scans everything again when it was off for more than 6 hours or when the root folder changed.

### Changed

- **Next seasons** on the dashboard opens **Watched, next one not monitored** when there is room for it beside **Free up space**.
- **Sync all** no longer scans the files while their changes are followed. **Scan now** in **Settings → General** still does.
- The weekly scan waits up to a day for the daily refresh of Radarr, or else the maintenance of Plex, because the disks are awake then.

### Fixed

- A quick sync that finds a change, the daily sync and marking a title no longer look up files on the disk, which could wake sleeping disks. Files that are gone from the disk but still in Plex are now found when they are deleted, or by a file scan.
- **Connection lost** only says that it is reconnecting during an attempt. In between, it counts down to the next one.
- The top of a page shows one progress bar during a sync, also while the page loads or a file scan runs at the same time.

## [0.4.2] - 2026-12-29

### Changed

- Every play in **Watched by** says how much of it was watched, not only the ones that were stopped early.

### Fixed

- The page no longer scrolls behind an open side panel, or behind the menu on phones.
- After coming back to the page on a phone, **Connection lost** could stay for more than a minute, until you reloaded the page. It now gives up on a stuck attempt after 5 seconds, and reloads by itself if that does not help.

## [0.4.1] - 2026-12-29

### Added

- **Next seasons** lists the shows that ended and are all downloaded, so you can unmonitor them and Sonarr stops replacing their files with better ones. The details of such a show say so too. When one of them gets a new season and someone finished the last one, it is suggested to be monitored again.
- The lists of **Next seasons** have a button that changes all of their shows at once, with one **Undo**.

### Changed

- The button below **Suggested to delete** marks all of the suggestions, not only the ones shown.
- Back in the browser closes an open side panel, or the menu on phones, instead of leaving the page.
- The menu that opens a title in another app shows the icon of each app. On phones, the choices of a menu are further apart.
- In a menu with several torrents, each one starts with what tells it apart, such as the episode or the category, instead of the same long name. They come after the apps, and the menu stays on the screen of a phone. **All details** still has the full names.
- A torrent that seeds says **Seeding**, without **(idle)**. That changes too fast to mean anything here.
- **Check again** in **Where to delete** only looks up that title, in its apps and on the disk, instead of syncing everything. The window stays open and says for each one whether it is deleted, what is left, or why it could not be checked.
- **Library** and **Logs** scroll with the page, instead of having a second scrollbar in the table. The headers of the columns stay in view.
- A title in **Library** has its decision (mark, keep or undo) as icons on the row. When you open it, those become buttons with their names, next to **Where to delete** and **All details**.

### Fixed

- After following a link to another app on a phone, buttons such as the one that opens the links did nothing for up to 30 seconds, or a menu stayed open.
- When the connection to Statsarr was lost, the page stopped answering without a word, and stayed that way after a restart of Statsarr. Now it says **Connection lost** within 15 seconds and reconnects by itself.
- Opening a title or a window in **Library** moved the columns of the table a little.
- In a window of medium width, **All details** was missing in **Cleanup**, and columns of **Library** were cut off or hidden behind the buttons, even **Delete it?**.

## [0.4.0] - 2026-12-29

### Removed

- The **Plex**, **Radarr**, **Sonarr** and **qBittorrent** pages. **Library** has every title of theirs, and its links open the title in the app itself. Old bookmarks open **Library**.

### Changed

- The cards of the **Dashboard** have the same rows: one text size, names on the left, numbers on the right. On phones each fact stays on one line, and the buttons line up with the numbers. **Activity** starts with what needs you.
- A movie only shows its year when another movie or a show has the same name, like shows do. Searching with the year still works.
- **Library** is easier to read on phones: the whole width for the title, with the answer beside it, and the size and what was watched below. The buttons of a title are at the top of its details, now also **All details**. The search and the filters take less room.
- **Files**, **Logs** and **Settings** are easier to read on phones: file names and log messages have the whole width, and the buttons and fields of **Settings** line up. The storage map only shows on larger screens, because its names do not fit on a phone. The **Largest titles** below it stay.
- An open title in **Matches**, **All details** and the search include every torrent of a title. They only knew one per file, so cross-seeds were left out.
- Every play is behind the clock beside **Watched by**, instead of a link on the words.
- **All details** of a movie has the name of the movie as its title, not of its file. An episode that was not finished says so below its name in the watch history.
- The boxes to select titles in **Library** are hidden until you press **Select**. Then a click on a title selects it.

### Fixed

- Movies on a Blu-ray or DVD folder, in a disc image or in RAR files were not in **Library**. Games and software still are not.
- When a download was matched by its size, only one of several torrents with that file was linked, so **Where to delete** missed the others.
- Texts and icons in buttons and rows of the **Dashboard** and **Library** sat a little too high.
- On phones, the dialogs are as wide as the cards, their buttons line up with their fields, and the icons of a marked title stay on one line.
- On phones, a message such as **Marked for deletion** touched the left side of the screen.
- On phones, the arrow of a title in **Library** was over the edge of its card, and the details had a wide empty margin on the left.

## [0.3.2] - 2026-12-28

### Added

- **Watched by** in an open title in **Library** shows every play of the whole show or movie, by person and season, with a link to Tautulli. It used to open the Plex page, which says nothing about plays.
- **Watched by** says from when to when each person watched, and what they watched again. Hover over a season to see who watched it and when.

### Changed

- People have the name that Tautulli shows, instead of their account name. **Settings** still links the account names.

### Fixed

- A season that Sonarr waits for said **Not downloaded** when there was no suggestion to stop the show. It always says **Monitored** now.
- **Free up space** on the dashboard repeated every sync error from **Needs attention**. They are listed once now, and **Needs attention** names every source that is out of date.

## [0.3.1] - 2026-12-28

### Changed

- An open title in **Library** shows what deleting it frees right after its score, then who watched it.

### Fixed

- An open show in **Library** left out seasons that are not monitored in Sonarr and have no files. They are listed now, in orange when Sonarr waits for a later season.
- **Next seasons** listed shows with nothing to stop, because only the season that is airing is still monitored. Statsarr never stops a season halfway.

## [0.3.0] - 2026-12-28

### Added

- Select several titles in **Library** to mark, keep or unmark them at once, and **Mark these 5 for deletion** on the dashboard.
- **Undo** after marking, unmarking and keeping, everywhere. It puts back what was there before.
- **Library** shows how many titles are suggested and marked, and their size. Select one to list only those.
- **Use automatic match** in **Fix match** removes a match that was made by hand.
- **Settings** says which tabs have unsaved changes, can discard them, and asks before you leave. What you typed stays when you look at another tab.
- The sign-in with Plex can be cancelled.
- **Larger than**, **Watched** and **Added** in the filters of **Library**. They replace the filters in the column headers, which **Clear all** did not clear.
- **Fix match** in the details of a title in **Matches**, for each file.
- **Kept while seeding** on the dashboard opens the list of those titles, and shows their size.
- **Settings** shows when and why the last sync of an app failed, with a mark on its tab.
- **Sort by** in **Library** on phones.
- **Users** in **Settings** suggests the names that were synced, and lists who asked for titles but is not found in Tautulli.
- **Skip to content** for the keyboard, before the menu.
- **Requests waiting for you** in **Activity**: requests to approve and requests that failed, with a link to Seer.
- **Not on disk, still in Plex** in **Activity**: files that were deleted or replaced, and where an old copy is left. **Empty Plex trash** makes Plex forget them. It refuses when Statsarr can't see all folders of a library, because Plex would also forget what is on a drive that is not connected.
- **Removed** in **Activity**: titles that are gone from Radarr or Sonarr, and requests that are gone from Seer, with the date a sync noticed it. It starts empty, and lists what you delete from now on.

### Changed

- The details of **Activity** start with what you can act on, then the stats.
- **Matching** is now called **Library**. Its address and your links to it stay the same.
- **Mark** and **Keep** have the same icons on the dashboard and in **Library**, with their name on hover, and are larger on phones. On the dashboard, **Keep** was a cross named **Remove from list**.
- **Priority** in **Library** is now **Delete it?**, with **Yes**, **Probably** or **Maybe**, and says **Marked** or **Kept** once you decided. The dashboard shows the same answer and score.
- **Library** sorts titles that can't be suggested yet, such as those that seed, by the score that shows, then by space.
- **Free up space** on the dashboard starts with the highest score, then what frees the most space, like **Cleanup**.
- **Delete** is now **Where to delete**. It says that Statsarr deletes nothing, shows the size, and has a button to open each app.
- A reason to keep a title is optional.
- **Never watched, added 3 years ago** replaces **Unwatched for 3 years**. When the title is older than the viewing history, it says so.
- Titles on the dashboard take one short line under their name. Hover over it for the rest, or open the title.
- Statsarr syncs when you open it and the data is more than 5 minutes old, and every 5 minutes while the dashboard is in view. This quick sync runs in the background and reads only what changed in Plex, Sonarr and Tautulli. It doesn't scan the files. The scheduled sync and **Sync all** still read everything, and so does opening Statsarr when that is more than 36 hours ago.
- The dashboard says how long ago the data was updated.
- **Save** in **Settings** saves only the fields of its own card. It used to save what was typed on other tabs too, without checking it.
- **Sync now** and **Scan now** in **Settings** wait until the changes are saved, because they use the saved details.
- **Fix match** on a season or a torrent is now on each of its files.
- **Fix match** shows where the file is and how large it is, asks if it is a movie or an episode, and lists the titles that look like the file first. The search finds words in any order, with the year, other languages and without accents.
- The dashboard names each app that failed to sync with the reason, and says what pauses the suggestions.
- **Test connection** says what is wrong: the app can't be reached, it refused the key, or it is another app.
- Each count above **Matches** is one filter now, instead of four. An empty table says which filters are on.
- A file that is gone from the disk but still in Plex no longer counts in sizes and suggestions. An open title in **Library** says **Not on disk, still in Plex**.
- Downloads that are not in Plex, Radarr or Sonarr have one name everywhere: **Downloads not in library**.
- The header of the table in **Library** and **Logs** stays in view while the rows scroll.
- All tabs of **Settings** fit on a large screen. On a smaller one, a list replaces them.
- **Edit** in **Settings** goes to the form, which names what you edit.
- **Plex** in **Settings** works like the other services: it checks the address, says whether you are signed in, and has **Sign in again** instead of the token.
- Before it clears or removes something, **Settings** says what happens here, that nothing changes in the app, and starts on **Cancel**. The button to clear data is away from **Save**.
- **Remote path** and **Local path** are behind a question that says when you need them, and **Full sync** is **Read all history again (slower)**.
- Examples in **Settings** are below the fields, so they stay when you type. Enter saves the form, except in **Users**.
- Unlinking a user can be undone.
- An open title in **Library** shows where its file is and its quality.
- **All details** opens with only the match. Open an app to see its record, now without internal numbers, and with sizes and states in words.
- **How it was matched**, **Certain**, **Not monitored in Sonarr** and similar words replace technical ones.
- The tip on **Delete it?** gives the main reason and the space it frees, not the whole calculation.
- **Clear all** in **Library** shows only when a filter is on. **Cleanup** has fewer filters: those on apps and downloads are in **Matches**, and **Tried, then dropped** is a choice of **Watched**.
- An open title in **Library** no longer repeats the buttons and the size of its row.
- The two **More** buttons on the dashboard say what they open.
- The storage map lists the color of each Radarr and Sonarr instance, and tells two releases of the same title apart.
- Long lists of shows on the dashboard start with 5.
- Messages in **Settings** are shorter, and the result of a sync shows once.
- Phones show how old the data is, and the list of largest titles starts with 10.

### Fixed

- A show that was marked for deletion had the score of one of its seasons, not of the whole show.
- The storage bar lost its parts for a moment while the dashboard refreshed.
- **Mark** and **Keep** in **Library** were cut off on small laptops and tablets.
- The keyboard focus was hardly visible on buttons and links.
- Screen readers hear which title an arrow opens, whether it is open, and what the choices of period, view and reason are.
- Escape closes dialogs, the details of a title and the menu on phones, and the keyboard goes back to where it was.
- The dashboard counted an episode that was only started as played, so it showed another number than **Library**.
- **Library** said **Kept** for titles that only wait for something else.
- An **Undo** that fails says so.
- **Fix match** on a whole season said that it was saved, but did nothing.
- **Fix match** dropped the second episode of a file with two episodes.
- Seer and Tautulli said that a sync was completed when there were no saved details to sync with.
- Linking a Seer name twice says that it is linked already.
- A setting that could not be saved closed the connection to the page, and lost what was typed.

## [0.2.3] - 2026-12-28

### Added

- **Delete** on the titles marked for deletion on the dashboard, with the same list as in **Matching**.
- **Missing files** in **Activity**: released movies and aired episodes that are monitored but have no file a day later, with a link to Radarr or Sonarr. It fills in after the next sync.

### Changed

- **Free up space** opens **Marked for deletion** when no suggestions are left, and lists the **Weaker suggestions** once those are gone too.
- A request says **Airing**, **Not released** or **Missing** instead of only **Waiting**. The dashboard counts what is still to come apart, such as "18 fulfilled · 1 airing".

## [0.2.2] - 2026-12-28

### Added

- **Delete** on a title marked for deletion lists everywhere to delete it, with a link to each: Radarr or Sonarr, every torrent in qBittorrent, and Plex for a title that neither Radarr nor Sonarr has. **Refresh** then syncs everything and scans the files. Statsarr itself still deletes nothing.

### Changed

- A title that you mark for deletion in **Matching** stays in its place until you change the filters, so that you can delete it right away.

## [0.2.1] - 2026-12-28

### Added

- **Free up space** shows what was cleaned up: the titles you marked for deletion that are gone, why and when, and the space they freed. A title counts once a file scan finds none of its files.
- Remove a show from **Next seasons** on the dashboard, with a reason and for how long, like in **Free up space**. Its details in **Matching** and **Sonarr** show the reason and can put it back.
- An opened show in **Matching**, and its details, say what to do about its next season apart from whether to delete it: unmonitor it, monitor it, or leave it as it is. The seasons list shows which ones are monitored.
- **Unmonitor next seasons**, **Monitor next seasons**, **Unmonitor show** and **Unmonitor movie** change it in Sonarr or Radarr from Statsarr, with **Undo**. The first two are on the dashboard too, and **Fix**, there and in the opened show, makes a show that isn't monitored requestable in Seer again. Nothing changes when the title is not as Statsarr shows it any more, when someone has an open request for it in Seer, or during a sync. They start no search and delete nothing. A season that is still airing stays monitored. **Logs** says what each one changed, and what it was before.
- **Logs** shows what people do: titles marked for deletion or kept, shows left out of **Next seasons**, files matched by hand, titles cleaned up, and the connections and settings that changed. Keys, tokens and passwords are never in it.
- Mark or keep only one season from its details, and keep a title until a date.
- **Stop keeping** releases a title that was kept.
- **Settings** says when an app has no links because its **Web address** is missing.

### Changed

- Orange now only marks what needs a look or a decision. A title that just waits, such as one that still seeds, has no colour, and says "Don't delete" when it scores too low to be suggested anyway.
- A title on the dashboard opens in **Cleanup**, on its own and with its row open. So does a request that is still waiting for some of its episodes.
- Keeping a show only protects its files. It no longer hides the show from **Next seasons**.
- Long times are in months and years, such as "Unwatched for 3 years" instead of "1209 days".
- **Next seasons** on the dashboard says how long ago a show was played instead of the date, and starts with the size like **Free up space**.
- **Cleanup** says **Never watched** for a title in Plex that nobody played. A dash now only means that it is not in Plex.
- **Matches** starts with the title of a movie or show instead of its file name, and shows the season in Sonarr instead of the file of one episode.
- A sync writes about 25 lines in **Logs** instead of hundreds, and one that fails gives one error instead of up to three.
- **Added** in the **Matching** table shows the day without the time.
- **Watched by** shows the day beside each name, and the seasons list keeps each season on one line.
- The details of a title have the same buttons as its row in **Cleanup**, instead of a list of policies. What applies to the whole show or movie is apart from what applies to only the open season or version.

### Fixed

- The dashboard no longer jumps when a title is marked for deletion or removed from the list.
- The message after removing a title from the list closes by itself after 10 seconds.

## [0.2.0] - 2026-12-27

### Added

- **Matching** shows how far people got with each title, such as "1 of 10 · S01E02". Its details list every viewer, including whoever requested it.
- Filter for titles that were tried, then dropped.
- **List** filter on **Matching**, to pick a dashboard list such as "Suggested to delete" and combine it with other filters.
- Opening a row in **Cleanup** answers whether to delete the title: why, who watched it and what changes. **Mark for deletion** and **Keep** are there too. Every title has the same boxes and lines in the same place.
- An opened row in **Cleanup** links to its torrents on the **qBittorrent** page and to the title on the **Radarr**, **Sonarr** and **Plex** pages, which then show only that title. When it is still monitored, the link opens Radarr or Sonarr to change that.
- **Next seasons** on the dashboard lists the shows that Sonarr would download more of while nobody finished their latest season: 80% of its episodes by one person. Seasons that arrived in the last 30 days and shows played in that time don't count. It says what to change for each one, such as "Set No New Seasons · Turn off season 3", and a link to it in Sonarr. A season can then still be requested in Seer.
- It also lists the shows whose latest season someone did finish, but whose next one Sonarr won't download, and shows that are not monitored, but have a season that nobody can request because Sonarr still monitors that season.

### Changed

- **Cleanup** has one row for each movie, also when you have it in several versions, such as 1080p and 4K. Opening it lists the versions, and each one can be marked on its own.
- **Cleanup** and the dashboard name movies by their title and year from Radarr, or else Plex, instead of the file name. Downloads that none of the services know get a title and quality read from their file name.
- Seasons that you have twice say so, such as "1080p + 4K".
- A movie only counts as tried, then dropped when it was stopped before 30%.
- Titles that still seed now show a score too, to see how much they are watched. They are still never suggested for deletion.
- A title that was tried, then dropped, scores like an unwatched one instead of a finished one, and its reason says so.
- A continuing show that nobody watches can be suggested for deletion once its next season is no longer monitored in Sonarr.
- **Cleanup** opens with the highest score first, then what frees the most space. **Free up space** on the dashboard starts with the largest titles, and its "See all" opens them in that order.
- Suggestions say "Delete", "Probably" or "Maybe" instead of "Critical", "Important" and "Normal", in calmer colours.
- Suggested titles can be marked or kept from their row in **Cleanup**, without opening it.
- Titles that free 50 GiB or more get 15 points for it instead of 10, so large ones that nobody watches are suggested sooner.
- Rows of **Matching** take two lines on a phone.
- **Matches** filters on the apps with the counts above the table. The filters that did the same are gone, and so are the icons in its column headers.
- The lines on the dashboard are shorter, with the size first and without the time of day.
- Unlinked downloads have a title on the storage map too, and requests on the dashboard name their season.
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
- **Sync all** reads plays and requests after Plex, so a title that was added again keeps its earlier plays right away.
- A season that is still airing is one row, such as "9 of 20 eps", instead of one for each episode. A season without files says "Not downloaded".
- Movies that Plex renamed to another language keep their earlier plays, so they no longer look unwatched.
- Starting a sync while the same service already syncs waits for it, and a title can no longer be stored twice.
- A change made while matches are being calculated is no longer missed.
- A Plex library that suddenly looks empty, such as when a disk is offline, no longer removes its titles. The other libraries still sync, and titles that moved to one of them don't count as missing.
- Space to free up, and "Leftover download", are no longer based on a file scan that is out of date.
- The files count as out of date once a scheduled scan was missed, instead of after two days.
- Requests that were partly watched by who asked for them say "not finished" instead of "unwatched".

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

[Unreleased]: https://github.com/hockeylagu/statsarr/compare/v0.6.2...HEAD
[0.6.2]: https://github.com/hockeylagu/statsarr/compare/v0.6.1...v0.6.2
[0.6.1]: https://github.com/hockeylagu/statsarr/compare/v0.6.0...v0.6.1
[0.6.0]: https://github.com/hockeylagu/statsarr/compare/v0.5.5...v0.6.0
[0.5.5]: https://github.com/hockeylagu/statsarr/compare/v0.5.4...v0.5.5
[0.5.4]: https://github.com/hockeylagu/statsarr/compare/v0.5.3...v0.5.4
[0.5.3]: https://github.com/hockeylagu/statsarr/compare/v0.5.2...v0.5.3
[0.5.2]: https://github.com/hockeylagu/statsarr/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/hockeylagu/statsarr/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/hockeylagu/statsarr/compare/v0.4.2...v0.5.0
[0.4.2]: https://github.com/hockeylagu/statsarr/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/hockeylagu/statsarr/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/hockeylagu/statsarr/compare/v0.3.2...v0.4.0
[0.3.2]: https://github.com/hockeylagu/statsarr/compare/v0.3.1...v0.3.2
[0.3.1]: https://github.com/hockeylagu/statsarr/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/hockeylagu/statsarr/compare/v0.2.3...v0.3.0
[0.2.3]: https://github.com/hockeylagu/statsarr/compare/v0.2.2...v0.2.3
[0.2.2]: https://github.com/hockeylagu/statsarr/compare/v0.2.1...v0.2.2
[0.2.1]: https://github.com/hockeylagu/statsarr/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/hockeylagu/statsarr/compare/v0.1.3...v0.2.0
[0.1.3]: https://github.com/hockeylagu/statsarr/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/hockeylagu/statsarr/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/hockeylagu/statsarr/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/hockeylagu/statsarr/releases/tag/v0.1.0

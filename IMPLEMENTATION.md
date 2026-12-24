# Statsarr implementation and verification log

Baseline is be0b420. The original 104 tests passed with dotnet test tests/Statsarr.Tests/Statsarr.Tests.csproj --no-restore. The two review plans were local, ignored files. This log preserves their acceptance criteria independently. Do not commit the local database, credentials or review drafts.

## Handoff

Implementation and automated checks are complete. Production sign-off is pending. The changes are in the working tree, including new source files, tests and the EF migration. No commit or deployment was made. Include untracked source, migration, test and log files when committing. The pre-existing .impeccable directory is unrelated.

### Operating the updated application

- Apply the usual application startup migration (PersistRetentionTagsAndCoverage). The migration adds columns only. Back up the production database before deploying. No live services need to be contacted during migration.
- Existing installs start with unproven viewing coverage. The next Tautulli sync performs a complete import before enabling watch-based scores. Failed syncs preserve the previous successful timestamp. A disconnected or incomplete history pauses scoring. Run a full Arr and Seer sync to populate tags and request metadata. Refresh the configured file scan for allocation checks.
- The optional configuration below uses Statsarr instance IDs and numeric Arr tag IDs. No tags are enabled by default. For example, Radarr instance 1 tag 4 protects a title permanently while mapped. Manual protection survives tag removal. Hours can be overridden using the service name shown in health. Use environment variables or normal .NET configuration. Never commit private settings.

```json
{
  "Deletion": {
    "FreshnessHours": { "Tautulli": 48, "Plex": 48 },
    "RetentionTags": { "Radarr-1-4": "KeepForever", "Sonarr-2-8": "HighReplayValue" }
  },
  "Storage": { "DailySnapshots": true }
}
```

- Daily collection runs at startup and UTC midnight, after a global sync and on manual refresh. The forecast uses the last 30 uninterrupted readings. Remote mounts are identified by source and path. Equal capacities alone never merge two disks. Multiple sources reporting one underlying device can each display it. No combined free-space total is inferred.
- Savings are estimates of verified local allocations for the exact scanned paths. Windows handles and Linux statx supply file identity, allocated bytes and link counts. Other platforms, inaccessible paths, remaining links and ambiguous ownership receive no credit. Filesystem snapshots, compression and shared blocks can change actual free space. No file deletion is performed.
- Request completion needs a mapped user, a reliable availability timestamp and complete requested episode coverage. Missing dates stay unknown. Library trends use the current Plex catalog and recorded history. No viewer names are displayed on the overview.
- Review the first refreshed rankings before production use. The local snapshot is old and is unsuitable for a real-world score comparison. On the controlled test library, the previously assumed 30 GiB bonus moved a 730-day inactive movie from 55 to 65. Removing the unverified bonus restores 55. The 60 GiB example drops from 41 to 31. The protected and replay examples retain the intended exclusions and 65/15 reference scores.

### Source map

- Services/DeletionRuleService.cs, RetentionPolicyService.cs and AllocationVerifier.cs calculate eligibility, retention aliases and space. MediaMatchingService.cs selects requests and refreshes cached scores.
- Services/Applications records per-service outcomes. ServiceHealthService.cs, StorageVolumeService.cs and DailyStorageWorker.cs handle health, capacity and projections.
- Services/DashboardInsights.cs contains shared filters, activity and request denominators and panel retry handling. Components/Pages/Home.razor and Components/Dashboard display the results.
- tests/Statsarr.Tests/ReviewAcceptanceTests.cs contains cross-cutting regression cases. MediaMatchingServiceTests.cs covers newest request selection and unverified size. DatabaseMigrationTests.cs verifies SQLite upgrades and model alignment.

## Work and acceptance checklist

- [x] 1. Persist sync attempts and failures for Plex, Tautulli, Seer and each Arr and torrent instance. Keep last successful timestamps. Show disconnected, failed, never synced and overdue separately. Default to 48 hours with service overrides. Pause dependent scoring on failure, missing history or stale data. Re-evaluate cached matches and dates.
- [x] 2. Resolve manual retention across Plex and Arr identities, renames, upgrades, seasons, specials and shared packs. Hold ambiguous matches. Add opt-in per-instance tag mappings. Strongest protection wins. Clearing a tag must preserve manual locks. Expired dates revert to Standard. Refresh the open drawer after saving.
- [x] 3. Protect forced transfers, newest applicable request (90 days), new additions (45), completed watches (60), partial playback from 20% (30) and active seasons. Require 80% completion, unique episode coverage per viewer and post-request completion. Preserve 24-hour replay separation and 40-point combined credit cap. A partial season must not earn completion or Disposable points. Keep the 65 and 15 reference scores.
- [x] 4. Separate logical media size, scanned paths, candidate size and verified allocated bytes. Verify file identity and link count. Count an allocation once only if no link survives. Unknown, shared or protected files add no savings. Apply 5 or 10 points at 12 or 25 GiB verified. Show only recommended and strongly recommended verified savings in the headline.
- [x] 5. Use source-aware volume identity, daily snapshots, visible timestamps and 7/30/90/365-day history with gaps. Require 30 consecutive fresh daily readings, unchanged capacity and positive growth. Test missing days, stale data, equal disks and capacity changes. 720 GiB free at 12 GiB/day gives 60 days.
- [x] 6. Make dashboard panels independently retryable. Prioritize capacity, service and matching issues, show three and expand. Link counts to matching filters. Separate normal unmanaged relationships from missing downloads. Show five actionable suggestions, policy and favorite lists, and a collapsed treemap. Check desktop and mobile layout.
- [x] 7. Compare new additions and first completions separately for movies and episodes. Report cohort use, known and unknown viewing coverage, fulfilled requests, time to fulfillment, mapped requester completion and unknowns. Require requested TV coverage. Keep individual activity off the shared dashboard.
- [x] 8. Exercise migration, fresh and stale data, protections, physical storage, filters, forecasts, panel failures and request denominators. Run the full suite and a local dashboard smoke test. Record results and limitations. Compare ranking on an isolated snapshot and leave owner sign-off for production. No automatic deletions.
- [x] 9. Only after acceptance, delete DASHBOARD-REVIEW.md, DASHBOARD-REVIEW.docx, DELETION-REVIEW.md and DELETION-REVIEW.docx. Keep this log.

## Verification and release handoff

- Final run on 24 December 2026 passed 118 tests, zero failed or skipped, including the SQLite upgrade and model alignment. Run dotnet test tests/Statsarr.Tests/Statsarr.Tests.csproj --no-restore. git diff --check passed.
- Headless Edge opened a local Development build with an isolated empty SQLite database and Storage__DailySnapshots=false. The dashboard loaded without retry errors or horizontal overflow at 390, 640, 1280 and 1440 CSS pixels. The seven Matching links navigated by keyboard Enter. The 7-day filter updated. Automated fixtures verify the exact 7 Radarr and 69 Sonarr union, fully matched exclusions and panel retry isolation.
- The initial smoke launch used a raw build in Production mode without published static assets. It could not load the UI. Development mode served the assets successfully. Use dotnet publish for deployment.
- The expanded dashboard audit is covered by native category links, neutral unmanaged labels, named service links, binary size units, keyboard treemap controls, wrapping chart toggles, scanned path scope, separated storage figures, visible sync warnings, explanatory pauses, forecast history and retryable panels.
- Remaining release validation is manual. Check focus at actual 200% browser zoom and screen reader announcements on the target device. The narrow viewport check is a reflow proxy. Confirm volume mappings, review top rank changes against fresh synchronized data and approve them before acting on recommendations. No external services were contacted for acceptance and no production data was migrated.
- If resuming, inspect git status --short first. Include new files listed in the source map and the generated migration designer. No repository commit, push or publish was requested.

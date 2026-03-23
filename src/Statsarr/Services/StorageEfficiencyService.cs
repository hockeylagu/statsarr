using Statsarr.Models;

namespace Statsarr.Services;

public class StorageEfficiencyService : IStorageEfficiencyService
{
    public MediaDonutModel GetMovieDonut(IEnumerable<MatchedMediaEntry> entries)
    {
        var movies = entries.Where(e => e.RadarrMovie != null || e.PlexMovie != null).ToList();
        var model = new MediaDonutModel
        {
            Title = "Movies Breakdown",
            TotalSize = movies.Sum(m => m.TotalSize)
        };

        foreach (var entry in movies)
        {
            string instance = entry.RadarrMovie?.RadarrInstance?.Name ?? "Plex (No Radarr)";
            string category = entry.RadarrMovie != null ? "Radarr" : "NotMatched";
            int? instanceIndex = entry.RadarrMovie?.RadarrInstanceId - 1;
            string title = entry.RadarrMovie?.Title ?? entry.PlexMovie?.Title ?? "Unknown";

            // Hierarchy (Instance -> Title)
            var instanceNode = GetOrCreate(model.DataPoints, instance, category, instanceIndex);
            var titleNode = GetOrCreate(instanceNode.Children, title, category, instanceIndex);

            long size = entry.TotalSize;
            titleNode.Size += size;
            instanceNode.Size += size;
        }

        // Direct
        model.DirectDataPoints = movies
            .GroupBy(m => m.RadarrMovie?.Title ?? m.PlexMovie?.Title ?? "Unknown")
            .Select(g => new MediaDonutDataPoint
            {
                Label = g.Key,
                Size = g.Sum(m => m.TotalSize)
            })
            .OrderByDescending(dp => dp.Size)
            .ToList();

        model.DataPoints = model.DataPoints.OrderByDescending(dp => dp.Size).ToList();
        foreach (var dp in model.DataPoints) SortRecursively(dp);

        return model;
    }

    public MediaDonutModel GetShowDonut(IEnumerable<MatchedMediaEntry> entries)
    {
        var shows = entries.Where(e => e.SonarrSeries != null || e.SonarrEpisode != null || e.PlexEpisode != null).ToList();
        var model = new MediaDonutModel
        {
            Title = "TV Shows Breakdown",
            TotalSize = shows.Sum(m => m.TotalSize)
        };

        foreach (var entry in shows)
        {
            var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
            string instance = series?.SonarrInstance?.Name ?? "Plex (No Sonarr)";
            string category = series != null ? "Sonarr" : "NotMatched";
            int? instanceIndex = series?.SonarrInstanceId - 1;
            string seriesTitle = series?.Title ?? entry.PlexEpisode?.Title ?? "Unknown Show";
            string epTitle = entry.IsSeasonGroup ? entry.FileName : (entry.SonarrEpisode?.Title ?? entry.PlexEpisode?.Title ?? entry.FileName);

            // Hierarchy (Instance -> Series -> Season -> Episode)
            var instanceNode = GetOrCreate(model.DataPoints, instance, category, instanceIndex);
            var seriesNode = GetOrCreate(instanceNode.Children, seriesTitle, category, instanceIndex);
            var seasonTitle = $"Season {entry.SeasonNumber ?? 0}";
            var seasonNode = GetOrCreate(seriesNode.Children, seasonTitle, category, instanceIndex);
            var epNode = GetOrCreate(seasonNode.Children, epTitle, category, instanceIndex);

            long size = entry.TotalSize;
            epNode.Size += size;
            seasonNode.Size += size;
            seriesNode.Size += size;
            instanceNode.Size += size;
        }

        // Direct (to Shows/Series)
        model.DirectDataPoints = shows
            .GroupBy(m => (m.SonarrSeries ?? m.SonarrEpisode?.Series)?.Title ?? m.PlexEpisode?.Title ?? "Unknown Show")
            .Select(g => new MediaDonutDataPoint
            {
                Label = g.Key,
                Size = g.Sum(m => m.TotalSize)
            })
            .OrderByDescending(dp => dp.Size)
            .ToList();

        model.DataPoints = model.DataPoints.OrderByDescending(dp => dp.Size).ToList();
        foreach (var dp in model.DataPoints) SortRecursively(dp);

        return model;
    }

    public MediaDonutModel GetTotalLibraryBreakdown(IEnumerable<MatchedMediaEntry> entries)
    {
        var model = new MediaDonutModel
        {
            Title = "Total Library Breakdown",
            TotalSize = entries.Sum(e => e.TotalSize)
        };

        var servicesNode = GetOrCreate(model.DataPoints, "Services", "Services");
        var notMatchedNode = GetOrCreate(model.DataPoints, "Not Matched", "NotMatched");
        var orphanNode = GetOrCreate(model.DataPoints, "Orphan", "Orphan");

        foreach (var entry in entries)
        {
            long size = entry.TotalSize;
            if (size == 0) continue;

            MediaDonutDataPoint? targetBranch = null;
            string instance = "Default";
            string category = "Other";
            int? instanceIndex = null;
            string itemLabel = entry.ArrTitle;
            if (string.IsNullOrEmpty(itemLabel)) itemLabel = entry.PlexTitle;
            if (string.IsNullOrEmpty(itemLabel)) itemLabel = entry.FileName;

            if (entry.RadarrMovie != null)
            {
                targetBranch = servicesNode;
                instance = entry.RadarrMovie.RadarrInstance?.Name ?? "Radarr (Unknown)";
                category = "Radarr";
                instanceIndex = entry.RadarrMovie.RadarrInstanceId - 1;
            }
            else if (entry.SonarrSeries != null || entry.SonarrEpisode != null)
            {
                targetBranch = servicesNode;
                var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
                instance = series?.SonarrInstance?.Name ?? "Sonarr (Unknown)";
                category = "Sonarr";
                instanceIndex = series?.SonarrInstanceId - 1;

                if (entry.IsSeasonGroup)
                {
                    itemLabel = $"{series?.Title ?? "Unknown"} - Season {entry.SeasonNumber}";
                }
                else
                {
                    itemLabel = series?.Title ?? "Unknown Show";
                }
            }
            else if (entry.PlexMovie != null || entry.PlexEpisode != null)
            {
                targetBranch = notMatchedNode;
                instance = "Plex";
                category = "NotMatched";
            }
            else
            {
                targetBranch = orphanNode;
                instance = "Downloads";
                category = "Orphan";
            }

            if (targetBranch != null)
            {
                MediaDonutDataPoint? parentNode = targetBranch;

                // For Services and Not Matched, keep the instance layer
                if (targetBranch != orphanNode)
                {
                    parentNode = GetOrCreate(targetBranch.Children, instance, category, instanceIndex);
                }

                // If Orphan, the group is just the category name (Orphan/Downloads)
                string? groupKey = targetBranch == orphanNode ? targetBranch.Label : instance;
                
                if (category == "Sonarr")
                {
                    var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
                    string showTitle = series?.Title ?? "Unknown Show";
                    string seasonTitle = $"Season {entry.SeasonNumber ?? 0}";
                    
                    var showNode = GetOrCreate(parentNode.Children, showTitle, category, instanceIndex);
                    var seasonNode = GetOrCreate(showNode.Children, seasonTitle, category, instanceIndex);

                    if (entry.IsSeasonGroup || entry.IsTorrentGroup)
                    {
                        foreach (var subEntry in entry.GroupedEntries)
                        {
                            var subFileNode = GetOrCreate(seasonNode.Children, subEntry.FileName, category, instanceIndex);
                            subFileNode.Size += subEntry.TotalSize;
                        }
                    }
                    else
                    {
                        var fileNode = GetOrCreate(seasonNode.Children, entry.FileName, category, instanceIndex);
                        fileNode.Size += size;
                    }

                    seasonNode.Size += size;
                    showNode.Size += size;
                    if (parentNode != targetBranch) parentNode.Size += size;
                    targetBranch.Size += size;
                }
                else
                {
                    var itemNode = GetOrCreate(parentNode.Children, itemLabel, category, instanceIndex);

                    if (entry.IsSeasonGroup || entry.IsTorrentGroup)
                    {
                        foreach (var subEntry in entry.GroupedEntries)
                        {
                            var subFileNode = GetOrCreate(itemNode.Children, subEntry.FileName, category, instanceIndex);
                            subFileNode.Size += subEntry.TotalSize;
                        }
                    }
                    else
                    {
                        var fileNode = GetOrCreate(itemNode.Children, entry.FileName, category, instanceIndex);
                        fileNode.Size += size;
                    }

                    itemNode.Size += size;
                    if (parentNode != targetBranch) parentNode.Size += size;
                    targetBranch.Size += size;
                }
            }
        }

        // Cleanup empty branches
        model.DataPoints = model.DataPoints.Where(dp => dp.Size > 0).OrderByDescending(dp => dp.Size).ToList();
        foreach (var dp in model.DataPoints) SortRecursively(dp);

        return model;
    }

    public MediaDonutModel GetPotentialSavingsDonut(IEnumerable<MatchedMediaEntry> entries)
    {
        var candidates = entries.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();
        var model = new MediaDonutModel
        {
            Title = "Potential Savings",
            TotalSize = candidates.Sum(m => m.TotalSize)
        };

        foreach (var entry in candidates)
        {
            string priority = entry.DeletionLevel.ToString();
            string itemLabel = entry.ArrTitle;
            if (string.IsNullOrEmpty(itemLabel)) itemLabel = entry.PlexTitle;
            if (string.IsNullOrEmpty(itemLabel)) itemLabel = entry.FileName;

            // Hierarchy (Priority -> Item)
            var priorityNode = GetOrCreate(model.DataPoints, priority);
            var itemNode = GetOrCreate(priorityNode.Children, itemLabel);

            long size = entry.TotalSize;
            itemNode.Size += size;
            priorityNode.Size += size;
        }

        // Direct
        model.DirectDataPoints = candidates
            .GroupBy(m => m.DeletionLevel.ToString())
            .Select(g => new MediaDonutDataPoint
            {
                Label = g.Key,
                Size = g.Sum(m => m.TotalSize),
                Category = g.Key
            })
            .OrderByDescending(dp => Enum.TryParse<DeletionPriority>(dp.Label, out var p) ? (int)p : 0)
            .ThenByDescending(dp => dp.Size)
            .ToList();

        model.DataPoints = model.DataPoints
            .OrderByDescending(dp => Enum.TryParse<DeletionPriority>(dp.Label, out var p) ? (int)p : 0)
            .ThenByDescending(dp => dp.Size)
            .ToList();
        foreach (var dp in model.DataPoints) SortRecursively(dp);

        return model;
    }

    private MediaDonutDataPoint GetOrCreate(List<MediaDonutDataPoint> list, string label, string? category = null, int? instanceIndex = null)
    {
        var dp = list.FirstOrDefault(x => x.Label == label);
        if (dp == null)
        {
            dp = new MediaDonutDataPoint { Label = label, Category = category, InstanceIndex = instanceIndex };
            list.Add(dp);
        }
        return dp;
    }

    private void SortRecursively(MediaDonutDataPoint dp)
    {
        if (dp.Children != null && dp.Children.Any())
        {
            dp.Children = dp.Children.OrderByDescending(c => c.Size).ToList();
            foreach (var child in dp.Children) SortRecursively(child);
        }
    }
}

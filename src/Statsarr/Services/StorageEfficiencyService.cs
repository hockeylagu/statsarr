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
            string monitored = entry.RadarrMovie?.Monitored == true ? "Monitored" : "Unmonitored";
            string title = entry.RadarrMovie?.Title ?? entry.PlexMovie?.Title ?? "Unknown";

            // Hierarchy
            var instanceNode = GetOrCreate(model.DataPoints, instance);
            var monitoredNode = GetOrCreate(instanceNode.Children, monitored);
            var titleNode = GetOrCreate(monitoredNode.Children, title);

            long size = entry.TotalSize;
            titleNode.Size += size;
            monitoredNode.Size += size;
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
            string monitored = series?.Monitored == true ? "Monitored" : "Unmonitored";
            string seriesTitle = series?.Title ?? entry.PlexEpisode?.Title ?? "Unknown Show";
            
            string epTitle = entry.IsSeasonGroup ? entry.FileName : (entry.SonarrEpisode?.Title ?? entry.PlexEpisode?.Title ?? entry.FileName);

            // Hierarchy
            var instanceNode = GetOrCreate(model.DataPoints, instance);
            var monitoredNode = GetOrCreate(instanceNode.Children, monitored);
            var seriesNode = GetOrCreate(monitoredNode.Children, seriesTitle);
            var epNode = GetOrCreate(seriesNode.Children, epTitle);

            long size = entry.TotalSize;
            epNode.Size += size;
            seriesNode.Size += size;
            monitoredNode.Size += size;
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

    private MediaDonutDataPoint GetOrCreate(List<MediaDonutDataPoint> list, string label)
    {
        var dp = list.FirstOrDefault(x => x.Label == label);
        if (dp == null)
        {
            dp = new MediaDonutDataPoint { Label = label };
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

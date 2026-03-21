using Statsarr.Models;

namespace Statsarr.Services;

public class StorageEfficiencyService : IStorageEfficiencyService
{
    public LibraryBreakdownNode GetLibraryBreakdown(IEnumerable<MatchedMediaEntry> entries)
    {
        var root = new LibraryBreakdownNode { Name = "Library Breakdown" };
        var movies = new LibraryBreakdownNode { Name = "Movies" };
        var shows = new LibraryBreakdownNode { Name = "Shows" };
        var torrents = new LibraryBreakdownNode { Name = "Torrents Only" };
        var orphans = new LibraryBreakdownNode { Name = "Orphans" };

        root.Children = new List<LibraryBreakdownNode> { movies, shows, torrents, orphans };

        foreach (var entry in entries)
        {
            if (entry.RadarrMovie != null)
            {
                AddToTree(movies, entry, entry.RadarrMovie.RadarrInstance?.Name ?? "Default", entry.RadarrMovie.Monitored, entry.RadarrMovie.Title);
            }
            else if (entry.SonarrSeries != null || entry.SonarrEpisode != null)
            {
                var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
                if (series != null)
                {
                    AddToTree(shows, entry, series.SonarrInstance?.Name ?? "Default", series.Monitored, series.Title);
                }
            }
            else if (entry.Status == MatchStatus.QbitOnly)
            {
                torrents.Size += entry.TotalSize;
            }
            else if (entry.Status == MatchStatus.PlexOnly)
            {
                orphans.Size += entry.TotalSize;
            }
        }

        // Parent sizes are already updated via AddToTree for Movies/Shows branches
        // but we need to ensure the top-level categories have correct sums.
        root.Size = movies.Size + shows.Size + torrents.Size + orphans.Size;

        return root;
    }

    private void AddToTree(LibraryBreakdownNode parent, MatchedMediaEntry entry, string instanceName, bool monitored, string title)
    {
        var instanceNode = GetOrCreate(parent, instanceName);
        var monitoredNode = GetOrCreate(instanceNode, monitored ? "Monitored" : "Unmonitored");
        var itemNode = GetOrCreate(monitoredNode, title);
        
        itemNode.Size += entry.TotalSize;
        monitoredNode.Size += entry.TotalSize;
        instanceNode.Size += entry.TotalSize;
        parent.Size += entry.TotalSize;
    }

    private LibraryBreakdownNode GetOrCreate(LibraryBreakdownNode parent, string name)
    {
        var node = parent.Children.FirstOrDefault(c => c.Name == name);
        if (node == null)
        {
            node = new LibraryBreakdownNode { Name = name };
            parent.Children.Add(node);
        }
        return node;
    }
}

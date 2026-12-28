using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Storage;

public class NetworkFoldersTests
{
    [Fact]
    public void ListsTheSameDetailsAsOpeningEachFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("statsarr-list-").FullName;
        try
        {
            var deep = Directory.CreateDirectory(Path.Combine(root, "Séries", "Season 1", "Empty")).Parent!.FullName;
            // More than one buffer of names.
            for (int i = 0; i < 600; i++) File.WriteAllBytes(Path.Combine(deep, $"Épisode {i:000} {new string('x', 60)}.mkv"), new byte[i * 20]);
            File.WriteAllText(Path.Combine(root, "movie.mkv"), "movie");

            var listed = NetworkFolders.Read(root, null, default)!;

            Assert.Equal(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order(), listed.Select(f => f.Path).Order());
            Assert.All(listed, f =>
            {
                var opened = AllocationVerifier.Inspect(f.Path)!;
                Assert.Equal((opened.Identity, opened.Size), (f.Allocation.Identity, f.Allocation.Size));
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AFolderThatCannotBeReadIsAnError()
    {
        if (OperatingSystem.IsWindows())
            Assert.Throws<IOException>(() => NetworkFolders.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()), null, default));
    }

    [Theory]
    [InlineData(@"\\server\data", true)]
    [InlineData(@"C:\media", false)]
    [InlineData("/data", false)]
    public void OnlyNetworkPathsAreListed(string path, bool expected) =>
        Assert.Equal(expected && OperatingSystem.IsWindows(), NetworkFolders.IsNetwork(path));
}

using Moq;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

public sealed class UnlinkedCopiesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("statsarr-copies-").FullName;
    private readonly byte[] _content = new byte[1_000_000];

    public UnlinkedCopiesTests() => new Random(1).NextBytes(_content);
    public void Dispose() => Directory.Delete(_root, true);

    private FileRecord Add(string path, byte[]? content = null, int links = 1, string? identity = null)
    {
        path = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content ?? _content);
        var file = AllocationVerifier.Inspect(path)!;
        return new() { FilePath = path, Size = file.Size, Identity = identity ?? file.Identity, Allocated = file.Allocated, HardlinkCount = links };
    }

    private void Mark(params FileRecord[] files) => UnlinkedCopies.Mark(files, _root, minSize: 1);

    [Fact]
    public void SameContent_PointsToTheFileWithTheMostLinks()
    {
        var library = Add("media/Dune (2021)/Dune.mkv");
        var download = Add("torrents/Dune.2021.mkv", links: 2);
        Mark(library, download);
        Assert.Equal(download.FilePath, library.CopyOf);
        Assert.Null(download.CopyOf);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999_999)]
    public void SameSizeButOtherContent_IsNotACopy(int changed)
    {
        var other = (byte[])_content.Clone();
        other[changed] ^= 1;
        var files = new[] { Add("media/a.mkv"), Add("torrents/a.mkv", other) };
        Mark(files);
        Assert.All(files, f => Assert.Null(f.CopyOf));
    }

    [Fact]
    public void UnchangedFiles_AreNotReadAgain()
    {
        var (library, download) = (Add("media/a.mkv"), Add("torrents/a.mkv"));
        Mark(library, download);
        Assert.True(library.CopyOf != null || download.CopyOf != null);

        // Other content with the same date: only a scan that reads it again would notice.
        var date = File.GetLastWriteTimeUtc(download.FilePath);
        File.WriteAllBytes(download.FilePath, new byte[_content.Length]);
        File.SetLastWriteTimeUtc(download.FilePath, date);
        Mark(library, download);
        Assert.True(library.CopyOf != null || download.CopyOf != null);

        File.SetLastWriteTimeUtc(download.FilePath, date.AddMinutes(1));
        Mark(library, download);
        Assert.Null(library.CopyOf ?? download.CopyOf);
    }

    [Theory]
    [InlineData("torrents/.RecycleBin/tv/a.mkv")]
    [InlineData("#recycle/a.mkv")]
    [InlineData("torrents/a.r00")]
    public void RecycledAndOtherFiles_AreSkipped(string path)
    {
        var files = new[] { Add("media/a.mkv"), Add(path) };
        Mark(files);
        Assert.All(files, f => Assert.Null(f.CopyOf));
    }

    [Fact]
    public void FilesOnOtherDisksOrAlreadyLinked_AreSkipped()
    {
        var library = Add("media/a.mkv");
        var otherDisk = Add("other/a.mkv", identity: "999:999:1");
        var linked = Add("torrents/a.mkv", identity: library.Identity);
        linked.CopyOf = "from an earlier scan";
        Mark(library, otherDisk, linked);
        Assert.All(new[] { library, otherDisk, linked }, f => Assert.Null(f.CopyOf));
    }

    [Fact]
    public async Task Dashboard_CountsPathsThatShareSpaceOnce()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            db.FileRecords.AddRange(
                new FileRecord { FilePath = "/data/a", Identity = "1:1:1", Allocated = 10 },
                new FileRecord { FilePath = "/data/b", Identity = "1:1:2", Allocated = 10, CopyOf = "/data/a" },
                new FileRecord { FilePath = "/data/c", Identity = "1:1:2", Allocated = 10, CopyOf = "/data/a" });
            await db.SaveChangesAsync();
        }
        var found = Assert.Single(await new DashboardInsights(factory, Mock.Of<IServiceHealthService>()).LoadMissingHardlinksAsync());
        Assert.Equal(("/data/a", 2, 10L), (found.Original, found.Copies.Count, found.Size));
    }
}

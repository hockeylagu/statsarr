using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Data;

public sealed class SettingsDraftTests : IDisposable
{
    private static readonly string[] Seer = [nameof(AppConfig.SeerUrl), nameof(AppConfig.SeerWebUrl), nameof(AppConfig.SeerApiKey)];
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateInMemory();
    private readonly AppConfigService _service;

    public SettingsDraftTests()
    {
        _service = new AppConfigService(_factory, NullLogger<AppConfigService>.Instance);
        using var db = _factory.CreateDbContext();
        db.AppConfigs.Add(new AppConfig { Id = 1, PlexUrl = "http://plex:32400", PlexLastSync = DateTime.UtcNow, SeerUrl = "http://seer:5055", SeerApiKey = "key" });
        db.SaveChanges();
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task SaveAsync_SavesOnlyItsOwnFields()
    {
        var draft = await SettingsDraft.LoadAsync(_service);
        draft.Values.PlexUrl = "http://half-ty";
        draft.Values.SeerApiKey = "new";

        await draft.SaveAsync(_service, Seer);

        var stored = await _service.GetConfigAsync();
        Assert.Equal("new", stored.SeerApiKey);
        Assert.Equal("http://plex:32400", stored.PlexUrl);
        Assert.NotNull(stored.PlexLastSync);
        // The other form keeps what was typed.
        Assert.False(draft.IsDirty(Seer));
        Assert.True(draft.IsDirty(nameof(AppConfig.PlexUrl)));
        Assert.Equal("http://half-ty", draft.Values.PlexUrl);
    }

    [Fact]
    public async Task SaveAsync_KeepsWhatAnotherWindowSaved()
    {
        var draft = await SettingsDraft.LoadAsync(_service);
        var other = await SettingsDraft.LoadAsync(_service);
        other.Values.PlexUrl = "http://plex-new:32400";
        await other.SaveAsync(_service, nameof(AppConfig.PlexUrl));

        draft.Values.SeerApiKey = "new";
        await draft.SaveAsync(_service, Seer);

        Assert.Equal("http://plex-new:32400", (await _service.GetConfigAsync()).PlexUrl);
        Assert.Equal("http://plex-new:32400", draft.Values.PlexUrl);
    }

    [Fact]
    public async Task Discard_GoesBackToWhatIsSaved_AndAnEmptiedFieldIsNoChange()
    {
        var draft = await SettingsDraft.LoadAsync(_service);
        draft.Values.SeerWebUrl = "";
        Assert.False(draft.IsDirty(Seer));

        draft.Values.SeerUrl = "http://other";
        Assert.True(draft.IsDirty(Seer));
        draft.Discard(Seer);

        Assert.False(draft.IsDirty(Seer));
        Assert.Equal("http://seer:5055", draft.Values.SeerUrl);
    }

    [Fact]
    public void Same_ComparesTheTextOfAForm()
    {
        var a = new RadarrInstance { Name = "radarr", Url = "http://radarr:7878" };
        Assert.True(SettingsDraft.Same(a, new RadarrInstance { Name = "radarr", Url = "http://radarr:7878", WebUrl = "" }));
        Assert.False(SettingsDraft.Same(a, new RadarrInstance { Name = "radarr", Url = "http://radarr:7879" }));
    }
}

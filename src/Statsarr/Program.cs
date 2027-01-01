using Statsarr.Components;
using Statsarr.Models;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Clients;
using MudBlazor.Services;
using Serilog;
using Statsarr.Helpers;
using Statsarr.Infrastructure;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // In a container everything that must survive an update goes in this one folder.
    var dataPath = builder.Configuration["DataPath"];
    if (!string.IsNullOrWhiteSpace(dataPath))
    {
        dataPath = Directory.CreateDirectory(dataPath).FullName;
        builder.Services.AddDataProtection()
            .SetApplicationName("Statsarr")
            .PersistKeysToFileSystem(Directory.CreateDirectory(Path.Combine(dataPath, "keys")));
    }
    else
    {
        dataPath = null;
    }

    // Add services to the container.
    builder.Services.AddRazorComponents()
        .AddInteractiveServerComponents(options =>
        {
            options.DetailedErrors = builder.Environment.IsDevelopment();
        })
        // A page that misses three of these knows that the connection is lost. See connection.js.
        .AddHubOptions(options => options.KeepAliveInterval = TimeSpan.FromSeconds(5));

    builder.Services.AddMudServices();

    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
    var csb = new SqliteConnectionStringBuilder(connectionString);
    if (!string.IsNullOrWhiteSpace(csb.DataSource)
        && !string.Equals(csb.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase)
        && !Path.IsPathRooted(csb.DataSource))
    {
        csb.DataSource = Path.Combine(dataPath ?? builder.Environment.ContentRootPath, csb.DataSource);
    }
    var resolvedConnectionString = csb.ToString();

    builder.Services.AddDbContextFactory<AppDbContext>(options =>
        options.UseSqlite(resolvedConnectionString)
            .AddInterceptors(new SqlitePragmaInterceptor()));

    builder.Services.AddScoped<IAppConfigService, AppConfigService>();
    builder.Services.AddScoped<IFileScannerService, FileScannerService>();
    builder.Services.AddHttpClient<IPlexClient, PlexClient>(client => client.Timeout = TimeSpan.FromMinutes(5));
    builder.Services.AddScoped<IPlexService, PlexService>();
    builder.Services.AddHttpClient<IQbittorrentClient, QbittorrentClient>(client => client.Timeout = TimeSpan.FromMinutes(5))
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseCookies = false });
    builder.Services.AddScoped<IQbittorrentService, QbittorrentService>();
    builder.Services.AddHttpClient<IRadarrClient, RadarrClient>(client => client.Timeout = TimeSpan.FromMinutes(5));
    builder.Services.AddScoped<IRadarrService, RadarrService>();
    builder.Services.AddHttpClient<ISonarrClient, SonarrClient>(client => client.Timeout = TimeSpan.FromMinutes(5));
    builder.Services.AddScoped<ISonarrService, SonarrService>();
    builder.Services.AddHttpClient<ITautulliClient, TautulliClient>(client => client.Timeout = TimeSpan.FromMinutes(5));
    builder.Services.AddScoped<ITautulliService, TautulliService>();
    builder.Services.AddHttpClient<ISeerClient, SeerClient>(client => client.Timeout = TimeSpan.FromMinutes(5));
    builder.Services.AddScoped<ISeerService, SeerService>();
    builder.Services.AddScoped<IMatchStore, SqliteMatchStore>();
    builder.Services.AddScoped<IMediaMatchingService, MediaMatchingService>();
    builder.Services.AddScoped<IManualMatchService, ManualMatchService>();
    builder.Services.AddScoped<IUserMappingService, UserMappingService>();
    builder.Services.AddScoped<IRetentionPolicyService, RetentionPolicyService>();
    builder.Services.AddScoped<Decisions>();
    builder.Services.AddScoped<AllocationVerifier>();
    builder.Services.AddSingleton<GoneFiles>();
    builder.Services.AddSingleton<AppPaths>();
    builder.Services.AddScoped<PlexTrash>();
    builder.Services.AddScoped<CleanupHistory>();
    builder.Services.AddScoped<MonitoringService>();
    builder.Services.AddScoped<MissingFiles>();
    builder.Services.AddScoped<FileOrigins>();
    builder.Services.AddScoped<RequestInsights>();
    builder.Services.AddScoped<NextSeasons>();
    builder.Services.AddScoped<DashboardInsights>();
    builder.Services.AddScoped<IDeletionRuleService, DeletionRuleService>();
    builder.Services.AddScoped<StorageMapService>();
    builder.Services.AddScoped<AppLinkService>();
    builder.Services.AddScoped<DeletionCheck>();
    builder.Services.AddScoped<TitleDeletion>();
    builder.Services.AddScoped<HardlinkMaker>();
    builder.Services.AddScoped<UnknownFiles>();
    builder.Services.AddScoped<FileApps>();
    builder.Services.AddScoped<LibraryLists>();
    if (builder.Configuration.GetValue("Storage:DailySnapshots", true))
        builder.Services.AddHostedService<DailyStorageWorker>();
    builder.Services.AddHostedService<ScheduledSyncWorker>();
    builder.Services.AddScoped<ScanTiming>();
    builder.Services.AddSingleton<FileWatcher>();
    builder.Services.AddHostedService(services => services.GetRequiredService<FileWatcher>());
    builder.Services.AddScoped<IStorageVolumeService, StorageVolumeService>();
    builder.Services.AddSingleton(builder.Configuration.GetSection("Deletion").Get<DeletionRuleOptions>() ?? new DeletionRuleOptions());
    builder.Services.AddScoped<IServiceHealthService, ServiceHealthService>();
    builder.Services.AddSingleton<SyncMonitor>();
    builder.Services.AddSingleton<LiveData>();
    builder.Services.AddScoped<ISynchronizationService, SynchronizationService>();

    var memorySink = new MemorySink();
    builder.Services.AddSingleton(memorySink);

    builder.Services.AddSerilog((services, lc) => lc
        // Every query and request would bury the lines that matter.
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
        .MinimumLevel.Override("System.Net.Http.HttpClient", Serilog.Events.LogEventLevel.Warning)
        .ReadFrom.Configuration(builder.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console()
        .WriteTo.File(Path.Combine(dataPath ?? AppDomain.CurrentDomain.BaseDirectory, "logs", "statsarr_.log"),
            rollingInterval: RollingInterval.Day,
            fileSizeLimitBytes: 10 * 1024 * 1024,
            rollOnFileSizeLimit: true,
            shared: true,
            flushToDiskInterval: TimeSpan.FromSeconds(1))
        .WriteTo.Sink(memorySink));

    var app = builder.Build();

    using (var scope = app.Services.CreateScope())
    {
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        using var db = factory.CreateDbContext();
        app.Logger.LogInformation("Statsarr {Version}", AppVersion.Current);
        if (DatabaseBackup.BeforeMigration(db) is { } backup)
            app.Logger.LogInformation("Database copied to {Backup} before the update", backup);
        if (db.Database.GetAppliedMigrations().Any()) db.Database.Migrate();
        else
        {
            // Some steps rebuild a table, and Entity Framework warns that stopping halfway leaves them unfinished.
            // A new database has nothing to lose. On an existing one the warning stays, next to the copy made above.
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
            using var newDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(options)
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.NonTransactionalMigrationOperationWarning)).Options);
            newDb.Database.Migrate();
        }
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        app.Logger.LogInformation("SQLite database ready at {DataSource} with WAL journal mode enabled", csb.DataSource);
        // A sync that was cut off may have saved new data without noting that the titles have to be linked again.
        scope.ServiceProvider.GetRequiredService<IMatchStore>().MarkStale();
    }

    // Configure the HTTP request pipeline.
    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Error", createScopeForErrors: true);
        // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
        app.UseHsts();
    }
    app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
    // The container only serves HTTP, and then there is nothing to redirect to.
    if (!string.IsNullOrEmpty(app.Configuration["HTTPS_PORTS"]) || !string.IsNullOrEmpty(app.Configuration["HTTPS_PORT"])
        || app.Configuration["URLS"]?.Contains("https://", StringComparison.OrdinalIgnoreCase) == true)
        app.UseHttpsRedirection();

    app.UseAntiforgery();

    app.MapStaticAssets();
    app.MapRazorComponents<App>()
        .AddInteractiveServerRenderMode();

    await app.RunAsync();
}
catch (HostAbortedException)
{
    // EF tooling stops host construction after obtaining the service provider.
    throw;
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}


using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddMatchedMediaMaterialization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "MatchesComputedAtUtc",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MatchesStale",
                table: "AppConfigs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "MatchesStateKey",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MatchedMediaRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ParentId = table.Column<int>(type: "INTEGER", nullable: true),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    MatchConfidence = table.Column<int>(type: "INTEGER", nullable: false),
                    IsSeasonGroup = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsTorrentGroup = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncompleteSeason = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsManualMatch = table.Column<bool>(type: "INTEGER", nullable: false),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    EpisodeCount = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalSize = table.Column<long>(type: "INTEGER", nullable: false),
                    VerifiedBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    PlexShowTvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    IsSeeding = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDownloaded = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsPolicyProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSuggestedFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDeletionPausedDueToStaleSync = table.Column<bool>(type: "INTEGER", nullable: false),
                    DeletionLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletionScore = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletionRule = table.Column<string>(type: "TEXT", nullable: false),
                    TopDeletionReason = table.Column<string>(type: "TEXT", nullable: true),
                    RetentionPolicy = table.Column<int>(type: "INTEGER", nullable: false),
                    RetentionKeepUntil = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    RetentionSource = table.Column<string>(type: "TEXT", nullable: false),
                    StableKey = table.Column<string>(type: "TEXT", nullable: false),
                    PlexMovieId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexMovieFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    RadarrMovieId = table.Column<int>(type: "INTEGER", nullable: true),
                    RadarrHistoryId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexEpisodeId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexEpisodeFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    AdditionalPlexEpisodeIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    SonarrSeriesId = table.Column<int>(type: "INTEGER", nullable: true),
                    SonarrEpisodeId = table.Column<int>(type: "INTEGER", nullable: true),
                    SonarrEpisode2Id = table.Column<int>(type: "INTEGER", nullable: true),
                    AdditionalSonarrEpisodeIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    SonarrHistoryId = table.Column<int>(type: "INTEGER", nullable: true),
                    TorrentId = table.Column<int>(type: "INTEGER", nullable: true),
                    TorrentFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    LinkedTorrentIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    TautulliHistoryIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    SeerRequestId = table.Column<int>(type: "INTEGER", nullable: true),
                    MatchReasonsJson = table.Column<string>(type: "TEXT", nullable: true),
                    DeletionReasonsJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MatchedMediaRecords", x => x.Id);
                });

            migrationBuilder.UpdateData(
                table: "AppConfigs",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "MatchesComputedAtUtc", "MatchesStale", "MatchesStateKey" },
                values: new object[] { null, true, null });

            migrationBuilder.CreateIndex(
                name: "IX_MatchedMediaRecords_DeletionScore",
                table: "MatchedMediaRecords",
                column: "DeletionScore");

            migrationBuilder.CreateIndex(
                name: "IX_MatchedMediaRecords_ParentId",
                table: "MatchedMediaRecords",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_MatchedMediaRecords_Status",
                table: "MatchedMediaRecords",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MatchedMediaRecords");

            migrationBuilder.DropColumn(
                name: "MatchesComputedAtUtc",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "MatchesStale",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "MatchesStateKey",
                table: "AppConfigs");
        }
    }
}

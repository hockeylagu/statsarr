using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class SplitTitlesAndScores : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // All of it was calculated, and so is what replaces it, at the next start.
            migrationBuilder.DropTable(
                name: "MatchedMediaRecords");
            migrationBuilder.Sql("UPDATE AppConfigs SET MatchesStale = 1, MatchesComputedAtUtc = NULL;");

            migrationBuilder.AddColumn<long>(
                name: "MatchesChoices",
                table: "AppConfigs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "MatchesFirstPlay",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MatchesScoresKey",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TitleKeys",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false, collation: "NOCASE"),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TitleKeys", x => new { x.Key, x.GroupId });
                });

            migrationBuilder.CreateTable(
                name: "Titles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    IsSeasonGroup = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsTorrentGroup = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncompleteSeason = table.Column<bool>(type: "INTEGER", nullable: false),
                    EpisodeCount = table.Column<int>(type: "INTEGER", nullable: false),
                    PlexShowTvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexMovieId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexMovieFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    RadarrMovieId = table.Column<int>(type: "INTEGER", nullable: true),
                    RadarrHistoryId = table.Column<int>(type: "INTEGER", nullable: true),
                    SeerRequestId = table.Column<int>(type: "INTEGER", nullable: true),
                    TotalSize = table.Column<long>(type: "INTEGER", nullable: false),
                    IsSeeding = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDownloaded = table.Column<bool>(type: "INTEGER", nullable: false),
                    HasFile = table.Column<bool>(type: "INTEGER", nullable: false),
                    FileCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AddedDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    EpisodeCountText = table.Column<string>(type: "TEXT", nullable: false),
                    PlexEpisodes = table.Column<string>(type: "TEXT", nullable: true),
                    FileTorrentIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    FileSeriesIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    StableKey = table.Column<string>(type: "TEXT", nullable: false),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    Frees = table.Column<long>(type: "INTEGER", nullable: true),
                    ShowFrees = table.Column<long>(type: "INTEGER", nullable: true),
                    IsMissingOnDisk = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsInLibrary = table.Column<bool>(type: "INTEGER", nullable: false),
                    ChangedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    MatchConfidence = table.Column<int>(type: "INTEGER", nullable: false),
                    IsManualMatch = table.Column<bool>(type: "INTEGER", nullable: false),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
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
                    MatchReasonsJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Titles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NextSeasons",
                columns: table => new
                {
                    TitleId = table.Column<int>(type: "INTEGER", nullable: false),
                    Stop = table.Column<bool>(type: "INTEGER", nullable: false),
                    SonarrSeriesId = table.Column<int>(type: "INTEGER", nullable: true),
                    Season = table.Column<int>(type: "INTEGER", nullable: true),
                    Completed = table.Column<int>(type: "INTEGER", nullable: false),
                    Total = table.Column<int>(type: "INTEGER", nullable: false),
                    User = table.Column<string>(type: "TEXT", nullable: true),
                    LastWatched = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RequestedBy = table.Column<string>(type: "TEXT", nullable: true),
                    SeasonSize = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NextSeasons", x => x.TitleId);
                    table.ForeignKey(
                        name: "FK_NextSeasons_Titles_TitleId",
                        column: x => x.TitleId,
                        principalTable: "Titles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TitleFiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TitleId = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    MatchConfidence = table.Column<int>(type: "INTEGER", nullable: false),
                    IsManualMatch = table.Column<bool>(type: "INTEGER", nullable: false),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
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
                    MatchReasonsJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TitleFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TitleFiles_Titles_TitleId",
                        column: x => x.TitleId,
                        principalTable: "Titles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TitleScores",
                columns: table => new
                {
                    TitleId = table.Column<int>(type: "INTEGER", nullable: false),
                    Choices = table.Column<long>(type: "INTEGER", nullable: false),
                    VerifiedBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    IsSuggestedFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDeletionPausedDueToStaleSync = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDropped = table.Column<bool>(type: "INTEGER", nullable: false),
                    ShouldUnmonitor = table.Column<bool>(type: "INTEGER", nullable: false),
                    DeletionLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletionScore = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletionRule = table.Column<string>(type: "TEXT", nullable: false),
                    TopDeletionReason = table.Column<string>(type: "TEXT", nullable: true),
                    DeletionReasonsJson = table.Column<string>(type: "TEXT", nullable: true),
                    RetentionPolicy = table.Column<int>(type: "INTEGER", nullable: false),
                    RetentionKeepUntil = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    RetentionSource = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TitleScores", x => x.TitleId);
                    table.ForeignKey(
                        name: "FK_TitleScores_Titles_TitleId",
                        column: x => x.TitleId,
                        principalTable: "Titles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "AppConfigs",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "MatchesChoices", "MatchesFirstPlay", "MatchesScoresKey" },
                values: new object[] { 0L, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_TitleFiles_TitleId",
                table: "TitleFiles",
                column: "TitleId");

            migrationBuilder.CreateIndex(
                name: "IX_Titles_GroupId",
                table: "Titles",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_Titles_StableKey",
                table: "Titles",
                column: "StableKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NextSeasons");

            migrationBuilder.DropTable(
                name: "TitleFiles");

            migrationBuilder.DropTable(
                name: "TitleKeys");

            migrationBuilder.DropTable(
                name: "TitleScores");

            migrationBuilder.DropTable(
                name: "Titles");

            migrationBuilder.DropColumn(
                name: "MatchesChoices",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "MatchesFirstPlay",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "MatchesScoresKey",
                table: "AppConfigs");

            migrationBuilder.CreateTable(
                name: "MatchedMediaRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AdditionalPlexEpisodeIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    AdditionalSonarrEpisodeIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    DeletionLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletionReasonsJson = table.Column<string>(type: "TEXT", nullable: true),
                    DeletionRule = table.Column<string>(type: "TEXT", nullable: false),
                    DeletionScore = table.Column<int>(type: "INTEGER", nullable: false),
                    EpisodeCount = table.Column<int>(type: "INTEGER", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    IncompleteSeason = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDeletionPausedDueToStaleSync = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDownloaded = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDropped = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsManualMatch = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsPolicyProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSeasonGroup = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSeeding = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSuggestedFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsTorrentGroup = table.Column<bool>(type: "INTEGER", nullable: false),
                    LinkedTorrentIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    MatchConfidence = table.Column<int>(type: "INTEGER", nullable: false),
                    MatchReasonsJson = table.Column<string>(type: "TEXT", nullable: true),
                    ParentId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexEpisodeFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexEpisodeId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexMovieFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexMovieId = table.Column<int>(type: "INTEGER", nullable: true),
                    PlexShowTvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                    RadarrHistoryId = table.Column<int>(type: "INTEGER", nullable: true),
                    RadarrMovieId = table.Column<int>(type: "INTEGER", nullable: true),
                    RetentionKeepUntil = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    RetentionPolicy = table.Column<int>(type: "INTEGER", nullable: false),
                    RetentionSource = table.Column<string>(type: "TEXT", nullable: false),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    SeerRequestId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShouldUnmonitor = table.Column<bool>(type: "INTEGER", nullable: false),
                    SonarrEpisode2Id = table.Column<int>(type: "INTEGER", nullable: true),
                    SonarrEpisodeId = table.Column<int>(type: "INTEGER", nullable: true),
                    SonarrHistoryId = table.Column<int>(type: "INTEGER", nullable: true),
                    SonarrSeriesId = table.Column<int>(type: "INTEGER", nullable: true),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    StableKey = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    TautulliHistoryIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    TopDeletionReason = table.Column<string>(type: "TEXT", nullable: true),
                    TorrentFileId = table.Column<int>(type: "INTEGER", nullable: true),
                    TorrentId = table.Column<int>(type: "INTEGER", nullable: true),
                    TotalSize = table.Column<long>(type: "INTEGER", nullable: false),
                    VerifiedBytes = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MatchedMediaRecords", x => x.Id);
                });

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
    }
}

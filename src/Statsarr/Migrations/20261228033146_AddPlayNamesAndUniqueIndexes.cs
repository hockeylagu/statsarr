using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddPlayNamesAndUniqueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Two syncs at the same time could store a title twice. Without this, the unique indexes would fail.
            foreach (var (table, key) in new[]
            {
                ("TorrentRecords", "QbittorrentInstanceId, Hash"),
                ("SonarrSeriesRecords", "SonarrInstanceId, SonarrSeriesId"),
                ("SonarrEpisodeRecords", "SonarrSeriesRecordId, SonarrEpisodeId"),
                ("SonarrHistoryRecords", "SonarrInstanceId, SonarrHistoryId"),
                ("RadarrMovieRecords", "RadarrInstanceId, RadarrMovieId"),
                ("RadarrHistoryRecords", "RadarrInstanceId, RadarrHistoryId"),
                ("PlexShowRecords", "PlexKey"),
                ("PlexMovieRecords", "PlexKey"),
                ("PlexEpisodeRecords", "PlexKey")
            })
                migrationBuilder.Sql($"DELETE FROM {table} WHERE Id NOT IN (SELECT MAX(Id) FROM {table} GROUP BY {key});");

            migrationBuilder.DropIndex(
                name: "IX_TorrentRecords_QbittorrentInstanceId",
                table: "TorrentRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId_SonarrSeriesId",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId_SonarrHistoryId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrEpisodeRecords_SonarrSeriesRecordId",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId_RadarrMovieId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId_RadarrHistoryId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexShowRecords_PlexKey",
                table: "PlexShowRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexMovieRecords_PlexKey",
                table: "PlexMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexEpisodeRecords_PlexKey",
                table: "PlexEpisodeRecords");

            migrationBuilder.AddColumn<int>(
                name: "EpisodeNumber",
                table: "TautulliHistoryRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SeasonNumber",
                table: "TautulliHistoryRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "TautulliHistoryRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Year",
                table: "TautulliHistoryRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MatchesRevision",
                table: "AppConfigs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.UpdateData(
                table: "AppConfigs",
                keyColumn: "Id",
                keyValue: 1,
                column: "MatchesRevision",
                value: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_TorrentRecords_QbittorrentInstanceId_Hash",
                table: "TorrentRecords",
                columns: new[] { "QbittorrentInstanceId", "Hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId_SonarrSeriesId",
                table: "SonarrSeriesRecords",
                columns: new[] { "SonarrInstanceId", "SonarrSeriesId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId_SonarrHistoryId",
                table: "SonarrHistoryRecords",
                columns: new[] { "SonarrInstanceId", "SonarrHistoryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SonarrEpisodeRecords_SonarrSeriesRecordId_SonarrEpisodeId",
                table: "SonarrEpisodeRecords",
                columns: new[] { "SonarrSeriesRecordId", "SonarrEpisodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId_RadarrMovieId",
                table: "RadarrMovieRecords",
                columns: new[] { "RadarrInstanceId", "RadarrMovieId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId_RadarrHistoryId",
                table: "RadarrHistoryRecords",
                columns: new[] { "RadarrInstanceId", "RadarrHistoryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlexShowRecords_PlexKey",
                table: "PlexShowRecords",
                column: "PlexKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlexMovieRecords_PlexKey",
                table: "PlexMovieRecords",
                column: "PlexKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlexEpisodeRecords_PlexKey",
                table: "PlexEpisodeRecords",
                column: "PlexKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TorrentRecords_QbittorrentInstanceId_Hash",
                table: "TorrentRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId_SonarrSeriesId",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId_SonarrHistoryId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrEpisodeRecords_SonarrSeriesRecordId_SonarrEpisodeId",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId_RadarrMovieId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId_RadarrHistoryId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexShowRecords_PlexKey",
                table: "PlexShowRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexMovieRecords_PlexKey",
                table: "PlexMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexEpisodeRecords_PlexKey",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "EpisodeNumber",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropColumn(
                name: "SeasonNumber",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Year",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropColumn(
                name: "MatchesRevision",
                table: "AppConfigs");

            migrationBuilder.CreateIndex(
                name: "IX_TorrentRecords_QbittorrentInstanceId",
                table: "TorrentRecords",
                column: "QbittorrentInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId_SonarrSeriesId",
                table: "SonarrSeriesRecords",
                columns: new[] { "SonarrInstanceId", "SonarrSeriesId" });

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId_SonarrHistoryId",
                table: "SonarrHistoryRecords",
                columns: new[] { "SonarrInstanceId", "SonarrHistoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_SonarrEpisodeRecords_SonarrSeriesRecordId",
                table: "SonarrEpisodeRecords",
                column: "SonarrSeriesRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId_RadarrMovieId",
                table: "RadarrMovieRecords",
                columns: new[] { "RadarrInstanceId", "RadarrMovieId" });

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId_RadarrHistoryId",
                table: "RadarrHistoryRecords",
                columns: new[] { "RadarrInstanceId", "RadarrHistoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlexShowRecords_PlexKey",
                table: "PlexShowRecords",
                column: "PlexKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexMovieRecords_PlexKey",
                table: "PlexMovieRecords",
                column: "PlexKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexEpisodeRecords_PlexKey",
                table: "PlexEpisodeRecords",
                column: "PlexKey");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddDatabaseIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId",
                table: "RadarrHistoryRecords");

            migrationBuilder.CreateIndex(
                name: "IX_UserMappings_SeerUsername",
                table: "UserMappings",
                column: "SeerUsername",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TorrentRecords_Hash",
                table: "TorrentRecords",
                column: "Hash");

            migrationBuilder.CreateIndex(
                name: "IX_TorrentRecords_QbittorrentInstanceId",
                table: "TorrentRecords",
                column: "QbittorrentInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_TorrentFileRecords_TorrentHash",
                table: "TorrentFileRecords",
                column: "TorrentHash");

            migrationBuilder.CreateIndex(
                name: "IX_TautulliHistoryRecords_PlexKey",
                table: "TautulliHistoryRecords",
                column: "PlexKey");

            migrationBuilder.CreateIndex(
                name: "IX_TautulliHistoryRecords_TautulliRowId",
                table: "TautulliHistoryRecords",
                column: "TautulliRowId");

            migrationBuilder.CreateIndex(
                name: "IX_TautulliHistoryRecords_User",
                table: "TautulliHistoryRecords",
                column: "User");

            migrationBuilder.CreateIndex(
                name: "IX_TautulliHistoryRecords_WatchedAt",
                table: "TautulliHistoryRecords",
                column: "WatchedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId_SonarrSeriesId",
                table: "SonarrSeriesRecords",
                columns: new[] { "SonarrInstanceId", "SonarrSeriesId" });

            migrationBuilder.CreateIndex(
                name: "IX_SonarrSeriesRecords_TvdbId",
                table: "SonarrSeriesRecords",
                column: "TvdbId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_Date",
                table: "SonarrHistoryRecords",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_EpisodeId",
                table: "SonarrHistoryRecords",
                column: "EpisodeId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId_SonarrHistoryId",
                table: "SonarrHistoryRecords",
                columns: new[] { "SonarrInstanceId", "SonarrHistoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_SonarrEpisodeRecords_SeriesId",
                table: "SonarrEpisodeRecords",
                column: "SeriesId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrEpisodeRecords_SonarrEpisodeId",
                table: "SonarrEpisodeRecords",
                column: "SonarrEpisodeId");

            migrationBuilder.CreateIndex(
                name: "IX_SeerRequestRecords_ExternalId",
                table: "SeerRequestRecords",
                column: "ExternalId");

            migrationBuilder.CreateIndex(
                name: "IX_SeerRequestRecords_TmdbId",
                table: "SeerRequestRecords",
                column: "TmdbId");

            migrationBuilder.CreateIndex(
                name: "IX_SeerRequestRecords_TvdbId",
                table: "SeerRequestRecords",
                column: "TvdbId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId_RadarrMovieId",
                table: "RadarrMovieRecords",
                columns: new[] { "RadarrInstanceId", "RadarrMovieId" });

            migrationBuilder.CreateIndex(
                name: "IX_RadarrMovieRecords_TmdbId",
                table: "RadarrMovieRecords",
                column: "TmdbId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_Date",
                table: "RadarrHistoryRecords",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_MovieId",
                table: "RadarrHistoryRecords",
                column: "MovieId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId_RadarrHistoryId",
                table: "RadarrHistoryRecords",
                columns: new[] { "RadarrInstanceId", "RadarrHistoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlexShowRecords_LibraryKey",
                table: "PlexShowRecords",
                column: "LibraryKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexShowRecords_PlexKey",
                table: "PlexShowRecords",
                column: "PlexKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexMovieRecords_LibraryKey",
                table: "PlexMovieRecords",
                column: "LibraryKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexMovieRecords_PlexKey",
                table: "PlexMovieRecords",
                column: "PlexKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexEpisodeRecords_LibraryKey",
                table: "PlexEpisodeRecords",
                column: "LibraryKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexEpisodeRecords_PlexKey",
                table: "PlexEpisodeRecords",
                column: "PlexKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlexEpisodeRecords_ShowPlexKey",
                table: "PlexEpisodeRecords",
                column: "ShowPlexKey");

            migrationBuilder.CreateIndex(
                name: "IX_ManualMatches_FileName",
                table: "ManualMatches",
                column: "FileName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FileRecords_FilePath",
                table: "FileRecords",
                column: "FilePath");

            migrationBuilder.CreateIndex(
                name: "IX_DirectoryRecords_FullPath",
                table: "DirectoryRecords",
                column: "FullPath");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UserMappings_SeerUsername",
                table: "UserMappings");

            migrationBuilder.DropIndex(
                name: "IX_TorrentRecords_Hash",
                table: "TorrentRecords");

            migrationBuilder.DropIndex(
                name: "IX_TorrentRecords_QbittorrentInstanceId",
                table: "TorrentRecords");

            migrationBuilder.DropIndex(
                name: "IX_TorrentFileRecords_TorrentHash",
                table: "TorrentFileRecords");

            migrationBuilder.DropIndex(
                name: "IX_TautulliHistoryRecords_PlexKey",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_TautulliHistoryRecords_TautulliRowId",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_TautulliHistoryRecords_User",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_TautulliHistoryRecords_WatchedAt",
                table: "TautulliHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId_SonarrSeriesId",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrSeriesRecords_TvdbId",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrHistoryRecords_Date",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrHistoryRecords_EpisodeId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId_SonarrHistoryId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrEpisodeRecords_SeriesId",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropIndex(
                name: "IX_SonarrEpisodeRecords_SonarrEpisodeId",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropIndex(
                name: "IX_SeerRequestRecords_ExternalId",
                table: "SeerRequestRecords");

            migrationBuilder.DropIndex(
                name: "IX_SeerRequestRecords_TmdbId",
                table: "SeerRequestRecords");

            migrationBuilder.DropIndex(
                name: "IX_SeerRequestRecords_TvdbId",
                table: "SeerRequestRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId_RadarrMovieId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrMovieRecords_TmdbId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_Date",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_MovieId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId_RadarrHistoryId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexShowRecords_LibraryKey",
                table: "PlexShowRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexShowRecords_PlexKey",
                table: "PlexShowRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexMovieRecords_LibraryKey",
                table: "PlexMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexMovieRecords_PlexKey",
                table: "PlexMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexEpisodeRecords_LibraryKey",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexEpisodeRecords_PlexKey",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexEpisodeRecords_ShowPlexKey",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropIndex(
                name: "IX_ManualMatches_FileName",
                table: "ManualMatches");

            migrationBuilder.DropIndex(
                name: "IX_FileRecords_FilePath",
                table: "FileRecords");

            migrationBuilder.DropIndex(
                name: "IX_DirectoryRecords_FullPath",
                table: "DirectoryRecords");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId",
                table: "SonarrSeriesRecords",
                column: "SonarrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId",
                table: "SonarrHistoryRecords",
                column: "SonarrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId",
                table: "RadarrMovieRecords",
                column: "RadarrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId",
                table: "RadarrHistoryRecords",
                column: "RadarrInstanceId");
        }
    }
}

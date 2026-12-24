using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddMatchingIdentifiers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DownloadId",
                table: "SonarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DownloadId",
                table: "RadarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImdbId",
                table: "PlexShowRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TmdbId",
                table: "PlexShowRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TvdbId",
                table: "PlexShowRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImdbId",
                table: "PlexMovieRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TmdbId",
                table: "PlexMovieRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_DownloadId",
                table: "SonarrHistoryRecords",
                column: "DownloadId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_DownloadId",
                table: "RadarrHistoryRecords",
                column: "DownloadId");

            migrationBuilder.CreateIndex(
                name: "IX_PlexShowRecords_TvdbId",
                table: "PlexShowRecords",
                column: "TvdbId");

            migrationBuilder.CreateIndex(
                name: "IX_PlexMovieRecords_TmdbId",
                table: "PlexMovieRecords",
                column: "TmdbId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SonarrHistoryRecords_DownloadId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_DownloadId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexShowRecords_TvdbId",
                table: "PlexShowRecords");

            migrationBuilder.DropIndex(
                name: "IX_PlexMovieRecords_TmdbId",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "DownloadId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "DownloadId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "ImdbId",
                table: "PlexShowRecords");

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "PlexShowRecords");

            migrationBuilder.DropColumn(
                name: "TvdbId",
                table: "PlexShowRecords");

            migrationBuilder.DropColumn(
                name: "ImdbId",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "PlexMovieRecords");
        }
    }
}

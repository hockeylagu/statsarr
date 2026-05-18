using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class CascadeDeleteHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrMovieRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_SonarrHistoryRecords_SonarrEpisodeRecords_SonarrEpisodeRecordId",
                table: "SonarrHistoryRecords");

            migrationBuilder.AddForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrMovieRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords",
                column: "RadarrMovieRecordId",
                principalTable: "RadarrMovieRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_SonarrHistoryRecords_SonarrEpisodeRecords_SonarrEpisodeRecordId",
                table: "SonarrHistoryRecords",
                column: "SonarrEpisodeRecordId",
                principalTable: "SonarrEpisodeRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrMovieRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_SonarrHistoryRecords_SonarrEpisodeRecords_SonarrEpisodeRecordId",
                table: "SonarrHistoryRecords");

            migrationBuilder.AddForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrMovieRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords",
                column: "RadarrMovieRecordId",
                principalTable: "RadarrMovieRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_SonarrHistoryRecords_SonarrEpisodeRecords_SonarrEpisodeRecordId",
                table: "SonarrHistoryRecords",
                column: "SonarrEpisodeRecordId",
                principalTable: "SonarrEpisodeRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}

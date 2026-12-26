using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddArrCurrentFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FileId",
                table: "SonarrHistoryRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FileId",
                table: "SonarrEpisodeRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FilePath",
                table: "SonarrEpisodeRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FileId",
                table: "RadarrMovieRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FilePath",
                table: "RadarrMovieRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FileId",
                table: "RadarrHistoryRecords",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FileId",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "FileId",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "FilePath",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "FileId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropColumn(
                name: "FilePath",
                table: "RadarrMovieRecords");

            migrationBuilder.DropColumn(
                name: "FileId",
                table: "RadarrHistoryRecords");
        }
    }
}

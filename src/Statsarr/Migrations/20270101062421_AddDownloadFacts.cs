using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddDownloadFacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DeleteReason",
                table: "SonarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Indexer",
                table: "SonarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsPack",
                table: "SonarrHistoryRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Quality",
                table: "SonarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReleaseSource",
                table: "SonarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "SonarrHistoryRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "DeleteReason",
                table: "RadarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Indexer",
                table: "RadarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Quality",
                table: "RadarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReleaseSource",
                table: "RadarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "RadarrHistoryRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeleteReason",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Indexer",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "IsPack",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Quality",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "ReleaseSource",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "DeleteReason",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Indexer",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Quality",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "ReleaseSource",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "RadarrHistoryRecords");
        }
    }
}

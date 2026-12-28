using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddWatchProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MonitorsNext",
                table: "SonarrSeriesRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDropped",
                table: "MatchedMediaRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ShouldUnmonitor",
                table: "MatchedMediaRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MonitorsNext",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropColumn(
                name: "IsDropped",
                table: "MatchedMediaRecords");

            migrationBuilder.DropColumn(
                name: "ShouldUnmonitor",
                table: "MatchedMediaRecords");
        }
    }
}

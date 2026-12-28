using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddMonitoredSeasons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AiringSeasons",
                table: "SonarrSeriesRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EmptySeasons",
                table: "SonarrSeriesRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MonitorsNewSeasons",
                table: "SonarrSeriesRecords",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiringSeasons",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropColumn(
                name: "EmptySeasons",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropColumn(
                name: "MonitorsNewSeasons",
                table: "SonarrSeriesRecords");
        }
    }
}

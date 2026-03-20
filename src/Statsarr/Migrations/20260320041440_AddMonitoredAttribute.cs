using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddMonitoredAttribute : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Monitored",
                table: "SonarrSeriesRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSync",
                table: "SonarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Monitored",
                table: "SonarrEpisodeRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Monitored",
                table: "RadarrMovieRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSync",
                table: "RadarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSync",
                table: "QbittorrentInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PlexLastSync",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SeerLastSync",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TautulliLastSync",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "AppConfigs",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "PlexLastSync", "SeerLastSync", "TautulliLastSync" },
                values: new object[] { null, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Monitored",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropColumn(
                name: "LastSync",
                table: "SonarrInstances");

            migrationBuilder.DropColumn(
                name: "Monitored",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "Monitored",
                table: "RadarrMovieRecords");

            migrationBuilder.DropColumn(
                name: "LastSync",
                table: "RadarrInstances");

            migrationBuilder.DropColumn(
                name: "LastSync",
                table: "QbittorrentInstances");

            migrationBuilder.DropColumn(
                name: "PlexLastSync",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "SeerLastSync",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "TautulliLastSync",
                table: "AppConfigs");
        }
    }
}

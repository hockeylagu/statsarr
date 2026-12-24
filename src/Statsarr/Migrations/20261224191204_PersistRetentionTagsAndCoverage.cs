using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class PersistRetentionTagsAndCoverage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TagIds",
                table: "SonarrSeriesRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Available",
                table: "SeerRequestRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "FulfilledAt",
                table: "SeerRequestRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedSeasons",
                table: "SeerRequestRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Aliases",
                table: "RetentionPolicies",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TagIds",
                table: "RadarrMovieRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HistoryImported",
                table: "AppConfigs",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.UpdateData(
                table: "AppConfigs",
                keyColumn: "Id",
                keyValue: 1,
                column: "HistoryImported",
                value: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TagIds",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropColumn(
                name: "Available",
                table: "SeerRequestRecords");

            migrationBuilder.DropColumn(
                name: "FulfilledAt",
                table: "SeerRequestRecords");

            migrationBuilder.DropColumn(
                name: "RequestedSeasons",
                table: "SeerRequestRecords");

            migrationBuilder.DropColumn(
                name: "Aliases",
                table: "RetentionPolicies");

            migrationBuilder.DropColumn(
                name: "TagIds",
                table: "RadarrMovieRecords");

            migrationBuilder.DropColumn(
                name: "HistoryImported",
                table: "AppConfigs");
        }
    }
}

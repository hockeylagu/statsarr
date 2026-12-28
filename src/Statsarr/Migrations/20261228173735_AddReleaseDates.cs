using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddReleaseDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AirDateUtc",
                table: "SonarrEpisodeRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "RadarrMovieRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "WantedSince",
                table: "RadarrMovieRecords",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AirDateUtc",
                table: "SonarrEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "RadarrMovieRecords");

            migrationBuilder.DropColumn(
                name: "WantedSince",
                table: "RadarrMovieRecords");
        }
    }
}

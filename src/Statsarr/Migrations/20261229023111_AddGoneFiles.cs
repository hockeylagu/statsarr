using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddGoneFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsGone",
                table: "PlexMovieFileRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Folders",
                table: "PlexLibraryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsGone",
                table: "PlexEpisodeFileRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsGone",
                table: "PlexMovieFileRecords");

            migrationBuilder.DropColumn(
                name: "Folders",
                table: "PlexLibraryRecords");

            migrationBuilder.DropColumn(
                name: "IsGone",
                table: "PlexEpisodeFileRecords");
        }
    }
}

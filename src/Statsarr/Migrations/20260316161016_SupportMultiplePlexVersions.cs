using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class SupportMultiplePlexVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AudioCodec",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "Bitrate",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "Container",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "Duration",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "FilePath",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "Resolution",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "Size",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "VideoCodec",
                table: "PlexMovieRecords");

            migrationBuilder.DropColumn(
                name: "AudioCodec",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "Bitrate",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "Container",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "Duration",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "FilePath",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "Resolution",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "Size",
                table: "PlexEpisodeRecords");

            migrationBuilder.DropColumn(
                name: "VideoCodec",
                table: "PlexEpisodeRecords");

            migrationBuilder.CreateTable(
                name: "PlexEpisodeFileRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlexEpisodeRecordId = table.Column<int>(type: "INTEGER", nullable: false),
                    FilePath = table.Column<string>(type: "TEXT", nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    Resolution = table.Column<string>(type: "TEXT", nullable: false),
                    Duration = table.Column<long>(type: "INTEGER", nullable: false),
                    Bitrate = table.Column<int>(type: "INTEGER", nullable: false),
                    VideoCodec = table.Column<string>(type: "TEXT", nullable: false),
                    AudioCodec = table.Column<string>(type: "TEXT", nullable: false),
                    Container = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlexEpisodeFileRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlexEpisodeFileRecords_PlexEpisodeRecords_PlexEpisodeRecordId",
                        column: x => x.PlexEpisodeRecordId,
                        principalTable: "PlexEpisodeRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PlexMovieFileRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PlexMovieRecordId = table.Column<int>(type: "INTEGER", nullable: false),
                    FilePath = table.Column<string>(type: "TEXT", nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    Resolution = table.Column<string>(type: "TEXT", nullable: false),
                    Duration = table.Column<long>(type: "INTEGER", nullable: false),
                    Bitrate = table.Column<int>(type: "INTEGER", nullable: false),
                    VideoCodec = table.Column<string>(type: "TEXT", nullable: false),
                    AudioCodec = table.Column<string>(type: "TEXT", nullable: false),
                    Container = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlexMovieFileRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlexMovieFileRecords_PlexMovieRecords_PlexMovieRecordId",
                        column: x => x.PlexMovieRecordId,
                        principalTable: "PlexMovieRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlexEpisodeFileRecords_PlexEpisodeRecordId",
                table: "PlexEpisodeFileRecords",
                column: "PlexEpisodeRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_PlexMovieFileRecords_PlexMovieRecordId",
                table: "PlexMovieFileRecords",
                column: "PlexMovieRecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlexEpisodeFileRecords");

            migrationBuilder.DropTable(
                name: "PlexMovieFileRecords");

            migrationBuilder.AddColumn<string>(
                name: "AudioCodec",
                table: "PlexMovieRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Bitrate",
                table: "PlexMovieRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Container",
                table: "PlexMovieRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "Duration",
                table: "PlexMovieRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "FilePath",
                table: "PlexMovieRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Resolution",
                table: "PlexMovieRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "Size",
                table: "PlexMovieRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "VideoCodec",
                table: "PlexMovieRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "AudioCodec",
                table: "PlexEpisodeRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "Bitrate",
                table: "PlexEpisodeRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Container",
                table: "PlexEpisodeRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "Duration",
                table: "PlexEpisodeRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "FilePath",
                table: "PlexEpisodeRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Resolution",
                table: "PlexEpisodeRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "Size",
                table: "PlexEpisodeRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "VideoCodec",
                table: "PlexEpisodeRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }
    }
}

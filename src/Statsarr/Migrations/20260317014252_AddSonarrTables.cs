using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddSonarrTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SonarrInstances",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false),
                    ApiKey = table.Column<string>(type: "TEXT", nullable: false),
                    RemotePath = table.Column<string>(type: "TEXT", nullable: false),
                    LocalPath = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SonarrInstances", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SonarrSeriesRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SonarrSeriesId = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Path = table.Column<string>(type: "TEXT", nullable: false),
                    TvdbId = table.Column<int>(type: "INTEGER", nullable: false),
                    SonarrInstanceId = table.Column<int>(type: "INTEGER", nullable: false),
                    LastUpdated = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SonarrSeriesRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SonarrSeriesRecords_SonarrInstances_SonarrInstanceId",
                        column: x => x.SonarrInstanceId,
                        principalTable: "SonarrInstances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SonarrEpisodeRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SonarrEpisodeId = table.Column<int>(type: "INTEGER", nullable: false),
                    SeriesId = table.Column<int>(type: "INTEGER", nullable: false),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    EpisodeNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    SonarrSeriesRecordId = table.Column<int>(type: "INTEGER", nullable: false),
                    LastUpdated = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SonarrEpisodeRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SonarrEpisodeRecords_SonarrSeriesRecords_SonarrSeriesRecordId",
                        column: x => x.SonarrSeriesRecordId,
                        principalTable: "SonarrSeriesRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SonarrHistoryRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SonarrHistoryId = table.Column<int>(type: "INTEGER", nullable: false),
                    EpisodeId = table.Column<int>(type: "INTEGER", nullable: false),
                    EventType = table.Column<string>(type: "TEXT", nullable: false),
                    SourcePath = table.Column<string>(type: "TEXT", nullable: false),
                    ImportedPath = table.Column<string>(type: "TEXT", nullable: false),
                    Date = table.Column<DateTime>(type: "TEXT", nullable: false),
                    SonarrInstanceId = table.Column<int>(type: "INTEGER", nullable: false),
                    SonarrEpisodeRecordId = table.Column<int>(type: "INTEGER", nullable: true),
                    LastUpdated = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SonarrHistoryRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SonarrHistoryRecords_SonarrEpisodeRecords_SonarrEpisodeRecordId",
                        column: x => x.SonarrEpisodeRecordId,
                        principalTable: "SonarrEpisodeRecords",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_SonarrHistoryRecords_SonarrInstances_SonarrInstanceId",
                        column: x => x.SonarrInstanceId,
                        principalTable: "SonarrInstances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SonarrEpisodeRecords_SonarrSeriesRecordId",
                table: "SonarrEpisodeRecords",
                column: "SonarrSeriesRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_SonarrEpisodeRecordId",
                table: "SonarrHistoryRecords",
                column: "SonarrEpisodeRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrHistoryRecords_SonarrInstanceId",
                table: "SonarrHistoryRecords",
                column: "SonarrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_SonarrSeriesRecords_SonarrInstanceId",
                table: "SonarrSeriesRecords",
                column: "SonarrInstanceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SonarrHistoryRecords");

            migrationBuilder.DropTable(
                name: "SonarrEpisodeRecords");

            migrationBuilder.DropTable(
                name: "SonarrSeriesRecords");

            migrationBuilder.DropTable(
                name: "SonarrInstances");
        }
    }
}

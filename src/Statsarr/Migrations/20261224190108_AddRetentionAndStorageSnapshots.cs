using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddRetentionAndStorageSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastSyncAttempt",
                table: "SonarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncError",
                table: "SonarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSyncAttempt",
                table: "RadarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncError",
                table: "RadarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSyncAttempt",
                table: "QbittorrentInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncError",
                table: "QbittorrentInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PlexLastAttempt",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlexLastError",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SeerLastAttempt",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SeerLastError",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TautulliLastAttempt",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TautulliLastError",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RetentionPolicies",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StableKey = table.Column<string>(type: "TEXT", nullable: false),
                    MediaType = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Policy = table.Column<int>(type: "INTEGER", nullable: false),
                    KeepUntilDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetentionPolicies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StorageSnapshots",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    VolumePath = table.Column<string>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false),
                    TotalBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    FreeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    CapturedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageSnapshots", x => x.Id);
                });

            migrationBuilder.UpdateData(
                table: "AppConfigs",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "PlexLastAttempt", "PlexLastError", "SeerLastAttempt", "SeerLastError", "TautulliLastAttempt", "TautulliLastError" },
                values: new object[] { null, null, null, null, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_RetentionPolicies_StableKey",
                table: "RetentionPolicies",
                column: "StableKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageSnapshots_VolumePath_CapturedAt",
                table: "StorageSnapshots",
                columns: new[] { "VolumePath", "CapturedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RetentionPolicies");

            migrationBuilder.DropTable(
                name: "StorageSnapshots");

            migrationBuilder.DropColumn(
                name: "LastSyncAttempt",
                table: "SonarrInstances");

            migrationBuilder.DropColumn(
                name: "LastSyncError",
                table: "SonarrInstances");

            migrationBuilder.DropColumn(
                name: "LastSyncAttempt",
                table: "RadarrInstances");

            migrationBuilder.DropColumn(
                name: "LastSyncError",
                table: "RadarrInstances");

            migrationBuilder.DropColumn(
                name: "LastSyncAttempt",
                table: "QbittorrentInstances");

            migrationBuilder.DropColumn(
                name: "LastSyncError",
                table: "QbittorrentInstances");

            migrationBuilder.DropColumn(
                name: "PlexLastAttempt",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "PlexLastError",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "SeerLastAttempt",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "SeerLastError",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "TautulliLastAttempt",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "TautulliLastError",
                table: "AppConfigs");
        }
    }
}

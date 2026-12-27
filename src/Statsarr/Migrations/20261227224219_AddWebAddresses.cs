using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddWebAddresses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TitleSlug",
                table: "SonarrSeriesRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WebUrl",
                table: "SonarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WebUrl",
                table: "RadarrInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WebUrl",
                table: "QbittorrentInstances",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlexMachineId",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlexWebUrl",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SeerWebUrl",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TautulliWebUrl",
                table: "AppConfigs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "AppConfigs",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "PlexMachineId", "PlexWebUrl", "SeerWebUrl", "TautulliWebUrl" },
                values: new object[] { null, null, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TitleSlug",
                table: "SonarrSeriesRecords");

            migrationBuilder.DropColumn(
                name: "WebUrl",
                table: "SonarrInstances");

            migrationBuilder.DropColumn(
                name: "WebUrl",
                table: "RadarrInstances");

            migrationBuilder.DropColumn(
                name: "WebUrl",
                table: "QbittorrentInstances");

            migrationBuilder.DropColumn(
                name: "PlexMachineId",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "PlexWebUrl",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "SeerWebUrl",
                table: "AppConfigs");

            migrationBuilder.DropColumn(
                name: "TautulliWebUrl",
                table: "AppConfigs");
        }
    }
}

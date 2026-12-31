using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class RemovePathMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LocalPath",
                table: "SonarrInstances");

            migrationBuilder.DropColumn(
                name: "RemotePath",
                table: "SonarrInstances");

            migrationBuilder.DropColumn(
                name: "LocalPath",
                table: "RadarrInstances");

            migrationBuilder.DropColumn(
                name: "RemotePath",
                table: "RadarrInstances");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LocalPath",
                table: "SonarrInstances",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RemotePath",
                table: "SonarrInstances",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LocalPath",
                table: "RadarrInstances",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RemotePath",
                table: "RadarrInstances",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }
    }
}

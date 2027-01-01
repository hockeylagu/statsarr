using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddDeleteReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DeleteReason",
                table: "SonarrHistoryRecords",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeleteReason",
                table: "RadarrHistoryRecords",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeleteReason",
                table: "SonarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "DeleteReason",
                table: "RadarrHistoryRecords");
        }
    }
}

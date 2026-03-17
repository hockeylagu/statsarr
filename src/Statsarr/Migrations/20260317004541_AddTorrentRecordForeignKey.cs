using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddTorrentRecordForeignKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TorrentRecordId",
                table: "TorrentFileRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Populate TorrentRecordId based on TorrentHash
            migrationBuilder.Sql(
                @"UPDATE TorrentFileRecords 
                  SET TorrentRecordId = (SELECT Id FROM TorrentRecords WHERE TorrentRecords.Hash = TorrentFileRecords.TorrentHash)
                  WHERE EXISTS (SELECT 1 FROM TorrentRecords WHERE TorrentRecords.Hash = TorrentFileRecords.TorrentHash)");

            // Delete TorrentFileRecords that don't have a matching TorrentRecord to avoid FK failure
            migrationBuilder.Sql(
                @"DELETE FROM TorrentFileRecords 
                  WHERE TorrentRecordId = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TorrentFileRecords_TorrentRecordId",
                table: "TorrentFileRecords",
                column: "TorrentRecordId");

            migrationBuilder.AddForeignKey(
                name: "FK_TorrentFileRecords_TorrentRecords_TorrentRecordId",
                table: "TorrentFileRecords",
                column: "TorrentRecordId",
                principalTable: "TorrentRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TorrentFileRecords_TorrentRecords_TorrentRecordId",
                table: "TorrentFileRecords");

            migrationBuilder.DropIndex(
                name: "IX_TorrentFileRecords_TorrentRecordId",
                table: "TorrentFileRecords");

            migrationBuilder.DropColumn(
                name: "TorrentRecordId",
                table: "TorrentFileRecords");
        }
    }
}

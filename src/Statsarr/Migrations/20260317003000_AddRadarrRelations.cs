using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddRadarrRelations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RadarrMovieRecordId",
                table: "RadarrHistoryRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId",
                table: "RadarrMovieRecords",
                column: "RadarrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId",
                table: "RadarrHistoryRecords",
                column: "RadarrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_RadarrHistoryRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords",
                column: "RadarrMovieRecordId");

            migrationBuilder.AddForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrInstances_RadarrInstanceId",
                table: "RadarrHistoryRecords",
                column: "RadarrInstanceId",
                principalTable: "RadarrInstances",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrMovieRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords",
                column: "RadarrMovieRecordId",
                principalTable: "RadarrMovieRecords",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_RadarrMovieRecords_RadarrInstances_RadarrInstanceId",
                table: "RadarrMovieRecords",
                column: "RadarrInstanceId",
                principalTable: "RadarrInstances",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrInstances_RadarrInstanceId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_RadarrHistoryRecords_RadarrMovieRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_RadarrMovieRecords_RadarrInstances_RadarrInstanceId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrMovieRecords_RadarrInstanceId",
                table: "RadarrMovieRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_RadarrInstanceId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_RadarrHistoryRecords_RadarrMovieRecordId",
                table: "RadarrHistoryRecords");

            migrationBuilder.DropColumn(
                name: "RadarrMovieRecordId",
                table: "RadarrHistoryRecords");
        }
    }
}

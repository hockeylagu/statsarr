using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddDirectoryTree : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DirectoryRecordId",
                table: "ScanResults",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DirectoryRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    FullPath = table.Column<string>(type: "TEXT", nullable: false),
                    ParentId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DirectoryRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DirectoryRecords_DirectoryRecords_ParentId",
                        column: x => x.ParentId,
                        principalTable: "DirectoryRecords",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ScanResults_DirectoryRecordId",
                table: "ScanResults",
                column: "DirectoryRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_DirectoryRecords_ParentId",
                table: "DirectoryRecords",
                column: "ParentId");

            migrationBuilder.AddForeignKey(
                name: "FK_ScanResults_DirectoryRecords_DirectoryRecordId",
                table: "ScanResults",
                column: "DirectoryRecordId",
                principalTable: "DirectoryRecords",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ScanResults_DirectoryRecords_DirectoryRecordId",
                table: "ScanResults");

            migrationBuilder.DropTable(
                name: "DirectoryRecords");

            migrationBuilder.DropIndex(
                name: "IX_ScanResults_DirectoryRecordId",
                table: "ScanResults");

            migrationBuilder.DropColumn(
                name: "DirectoryRecordId",
                table: "ScanResults");
        }
    }
}

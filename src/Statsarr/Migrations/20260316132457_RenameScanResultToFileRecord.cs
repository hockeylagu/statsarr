using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class RenameScanResultToFileRecord : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ScanResults");

            migrationBuilder.CreateTable(
                name: "FileRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FilePath = table.Column<string>(type: "TEXT", nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    HardlinkCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastScanned = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DirectoryRecordId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FileRecords_DirectoryRecords_DirectoryRecordId",
                        column: x => x.DirectoryRecordId,
                        principalTable: "DirectoryRecords",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_FileRecords_DirectoryRecordId",
                table: "FileRecords",
                column: "DirectoryRecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FileRecords");

            migrationBuilder.CreateTable(
                name: "ScanResults",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DirectoryRecordId = table.Column<int>(type: "INTEGER", nullable: true),
                    FilePath = table.Column<string>(type: "TEXT", nullable: false),
                    HardlinkCount = table.Column<int>(type: "INTEGER", nullable: false),
                    InPlex = table.Column<bool>(type: "INTEGER", nullable: false),
                    InQbit = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastScanned = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScanResults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScanResults_DirectoryRecords_DirectoryRecordId",
                        column: x => x.DirectoryRecordId,
                        principalTable: "DirectoryRecords",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ScanResults_DirectoryRecordId",
                table: "ScanResults",
                column: "DirectoryRecordId");
        }
    }
}

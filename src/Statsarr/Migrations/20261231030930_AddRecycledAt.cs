using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Statsarr.Migrations
{
    /// <inheritdoc />
    public partial class AddRecycledAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "RecycledAt",
                table: "FileRecords",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecycledAt",
                table: "FileRecords");
        }
    }
}

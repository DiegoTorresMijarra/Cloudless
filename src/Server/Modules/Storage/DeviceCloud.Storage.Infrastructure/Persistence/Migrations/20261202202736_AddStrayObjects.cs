using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Storage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStrayObjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stray_objects",
                schema: "storage",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stray_objects", x => x.Hash);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stray_objects_FirstSeenAt",
                schema: "storage",
                table: "stray_objects",
                column: "FirstSeenAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stray_objects",
                schema: "storage");
        }
    }
}

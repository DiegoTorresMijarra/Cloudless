using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Backup.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobLastEnabledAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastEnabledAt",
                schema: "backup",
                table: "backup_jobs",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastEnabledAt",
                schema: "backup",
                table: "backup_jobs");
        }
    }
}

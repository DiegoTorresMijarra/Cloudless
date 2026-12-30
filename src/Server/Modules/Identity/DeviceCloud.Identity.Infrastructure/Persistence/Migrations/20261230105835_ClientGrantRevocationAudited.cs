using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Identity.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClientGrantRevocationAudited : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RevocationAuditedAt",
                schema: "identity",
                table: "client_grants",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RevocationAuditedAt",
                schema: "identity",
                table: "client_grants");
        }
    }
}

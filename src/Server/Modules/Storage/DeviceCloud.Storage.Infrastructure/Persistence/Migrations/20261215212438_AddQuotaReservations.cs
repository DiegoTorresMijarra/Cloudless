using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Storage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotaReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ReservedBytes",
                schema: "storage",
                table: "usage_counters",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "quota_reservations",
                schema: "storage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HolderKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    HolderId = table.Column<Guid>(type: "uuid", nullable: false),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReservedBytes = table.Column<long>(type: "bigint", nullable: false),
                    RemainingBytes = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReleasedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleaseReason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_quota_reservations", x => x.Id);
                    table.CheckConstraint("ck_quota_reservations_bytes", "\"RemainingBytes\" >= 0 AND \"RemainingBytes\" <= \"ReservedBytes\"");
                    table.CheckConstraint("ck_quota_reservations_reserved", "\"ReservedBytes\" > 0");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_usage_counters_reserved",
                schema: "storage",
                table: "usage_counters",
                sql: "\"ReservedBytes\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_quota_reservations_SpaceId",
                schema: "storage",
                table: "quota_reservations",
                column: "SpaceId");

            migrationBuilder.CreateIndex(
                name: "IX_quota_reservations_State_ExpiresAt",
                schema: "storage",
                table: "quota_reservations",
                columns: new[] { "State", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "ux_quota_reservations_holder",
                schema: "storage",
                table: "quota_reservations",
                columns: new[] { "HolderKind", "HolderId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "quota_reservations",
                schema: "storage");

            migrationBuilder.DropCheckConstraint(
                name: "ck_usage_counters_reserved",
                schema: "storage",
                table: "usage_counters");

            migrationBuilder.DropColumn(
                name: "ReservedBytes",
                schema: "storage",
                table: "usage_counters");
        }
    }
}

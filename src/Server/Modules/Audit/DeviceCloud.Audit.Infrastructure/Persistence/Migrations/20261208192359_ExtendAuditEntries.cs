using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Audit.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExtendAuditEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AggregationKey",
                schema: "audit",
                table: "audit_entries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastAt",
                schema: "audit",
                table: "audit_entries",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "Outcome",
                schema: "audit",
                table: "audit_entries",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "PrincipalUserId",
                schema: "audit",
                table: "audit_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RepeatCount",
                schema: "audit",
                table: "audit_entries",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "SourceAddress",
                schema: "audit",
                table: "audit_entries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SpaceId",
                schema: "audit",
                table: "audit_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TargetId",
                schema: "audit",
                table: "audit_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WindowStart",
                schema: "audit",
                table: "audit_entries",
                type: "timestamp with time zone",
                nullable: true);

            // Existing rows stay readable: the new columns are copied from Details; the Space of old entries is unknown (null).
            migrationBuilder.Sql("""
                UPDATE audit.audit_entries SET
                    "Outcome" = left(COALESCE(NULLIF("Details"->>'outcome', ''), 'Succeeded'), 16),
                    "TargetId" = CASE WHEN "Details"->>'targetId' ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
                                      THEN ("Details"->>'targetId')::uuid END,
                    "SourceAddress" = left(NULLIF("Details"->>'sourceAddress', ''), 64),
                    "PrincipalUserId" = CASE
                        WHEN "PrincipalType" = 'User' THEN "PrincipalId"
                        WHEN "Details"->>'onBehalfOfUserId' ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
                            THEN ("Details"->>'onBehalfOfUserId')::uuid END,
                    "LastAt" = "At"
                """);

            migrationBuilder.CreateIndex(
                name: "IX_audit_entries_AggregationKey_WindowStart",
                schema: "audit",
                table: "audit_entries",
                columns: new[] { "AggregationKey", "WindowStart" },
                unique: true,
                filter: "\"AggregationKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_audit_entries_PrincipalUserId_At",
                schema: "audit",
                table: "audit_entries",
                columns: new[] { "PrincipalUserId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_audit_entries_SpaceId_At",
                schema: "audit",
                table: "audit_entries",
                columns: new[] { "SpaceId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_audit_entries_TargetId_At",
                schema: "audit",
                table: "audit_entries",
                columns: new[] { "TargetId", "At" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_audit_entries_AggregationKey_WindowStart",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropIndex(
                name: "IX_audit_entries_PrincipalUserId_At",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropIndex(
                name: "IX_audit_entries_SpaceId_At",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropIndex(
                name: "IX_audit_entries_TargetId_At",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "AggregationKey",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "LastAt",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "Outcome",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "PrincipalUserId",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "RepeatCount",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "SourceAddress",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "SpaceId",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "TargetId",
                schema: "audit",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "WindowStart",
                schema: "audit",
                table: "audit_entries");
        }
    }
}

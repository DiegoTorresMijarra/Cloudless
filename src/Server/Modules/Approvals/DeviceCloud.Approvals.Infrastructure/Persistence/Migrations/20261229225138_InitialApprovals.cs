using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Approvals.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "approvals");

            migrationBuilder.CreateTable(
                name: "approval_requests",
                schema: "approvals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequesterKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    RequesterCredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequesterSessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClientId = table.Column<string>(type: "text", nullable: true),
                    RequesterLabel = table.Column<string>(type: "text", nullable: false),
                    Operation = table.Column<string>(type: "text", nullable: false),
                    ParamsJson = table.Column<string>(type: "jsonb", nullable: false),
                    ParamsHash = table.Column<string>(type: "char(64)", nullable: false),
                    TargetsJson = table.Column<string>(type: "jsonb", nullable: false),
                    TargetNodeIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: false),
                    AiTextJson = table.Column<string>(type: "jsonb", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedSessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExecutingSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExecutingInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResultJson = table.Column<string>(type: "jsonb", nullable: true),
                    FailureCode = table.Column<string>(type: "text", nullable: true),
                    McpCallId = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    DecidedBySuperadmin = table.Column<bool>(type: "boolean", nullable: false),
                    OwnerAcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reauthenticated = table.Column<bool>(type: "boolean", nullable: false),
                    DeliveredAsTask = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_approval_requests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "confirmation_nonces",
                schema: "approvals",
                columns: table => new
                {
                    Jti = table.Column<Guid>(type: "uuid", nullable: false),
                    CredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_confirmation_nonces", x => x.Jti);
                });

            migrationBuilder.CreateIndex(
                name: "IX_approval_requests_OwnerUserId_Status_CreatedAt",
                schema: "approvals",
                table: "approval_requests",
                columns: new[] { "OwnerUserId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_pending_duplicate",
                schema: "approvals",
                table: "approval_requests",
                columns: new[] { "RequesterCredentialId", "Operation", "ParamsHash" },
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_approval_requests_Status_ExecutingSince",
                schema: "approvals",
                table: "approval_requests",
                columns: new[] { "Status", "ExecutingSince" });

            migrationBuilder.CreateIndex(
                name: "IX_approval_requests_Status_ExpiresAt",
                schema: "approvals",
                table: "approval_requests",
                columns: new[] { "Status", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_confirmation_nonces_ExpiresAt",
                schema: "approvals",
                table: "confirmation_nonces",
                column: "ExpiresAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "approval_requests",
                schema: "approvals");

            migrationBuilder.DropTable(
                name: "confirmation_nonces",
                schema: "approvals");
        }
    }
}

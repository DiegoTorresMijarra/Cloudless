using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Ingest.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ingest");

            migrationBuilder.CreateTable(
                name: "ingest_maintenance_runs",
                schema: "ingest",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Stats = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ingest_maintenance_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "uploads",
                schema: "ingest",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(22)", maxLength: 22, nullable: false, collation: "C"),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CorrelationId = table.Column<Guid>(type: "uuid", nullable: false),
                    GrantKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    BaseNodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    RelativeDirectory = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    FileName = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    NodePath = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    Sha256 = table.Column<string>(type: "char(64)", nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    SourceMTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    QuotaReservationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReservedShareBytes = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TusResourceId = table.Column<string>(type: "character varying(22)", maxLength: 22, nullable: true, collation: "C"),
                    Offset = table.Column<long>(type: "bigint", nullable: false),
                    StagingKey = table.Column<string>(type: "character varying(22)", maxLength: 22, nullable: true, collation: "C"),
                    ResourceCreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastActivityAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinalizeLeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinalizeToken = table.Column<string>(type: "character varying(22)", maxLength: 22, nullable: true, collation: "C"),
                    CancelRequested = table.Column<bool>(type: "boolean", nullable: false),
                    CancelReason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Result = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    NodeId = table.Column<Guid>(type: "uuid", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_uploads", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ingest_maintenance_runs_Kind_StartedAt",
                schema: "ingest",
                table: "ingest_maintenance_runs",
                columns: new[] { "Kind", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_uploads_CorrelationId_State",
                schema: "ingest",
                table: "uploads",
                columns: new[] { "CorrelationId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_uploads_DeviceId_State",
                schema: "ingest",
                table: "uploads",
                columns: new[] { "DeviceId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_uploads_State_LastActivityAt",
                schema: "ingest",
                table: "uploads",
                columns: new[] { "State", "LastActivityAt" });

            migrationBuilder.CreateIndex(
                name: "UX_uploads_CorrelationId_GrantKey",
                schema: "ingest",
                table: "uploads",
                columns: new[] { "CorrelationId", "GrantKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_uploads_TusResourceId",
                schema: "ingest",
                table: "uploads",
                column: "TusResourceId",
                unique: true,
                filter: "\"TusResourceId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ingest_maintenance_runs",
                schema: "ingest");

            migrationBuilder.DropTable(
                name: "uploads",
                schema: "ingest");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Backup.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "backup");

            migrationBuilder.CreateTable(
                name: "backup_jobs",
                schema: "backup",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetFolderNodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceRootNodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeleteMode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Filters = table.Column<string>(type: "jsonb", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    RunRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    LastSuccessfulRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    OverdueSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    ScheduleChargingOnly = table.Column<bool>(type: "boolean", nullable: false),
                    ScheduleCronExpression = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ScheduleIntervalMinutes = table.Column<int>(type: "integer", nullable: true),
                    ScheduleKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ScheduleTimeZoneId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ScheduleWifiOnly = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_jobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "backup_maintenance_runs",
                schema: "backup",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Stats = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_maintenance_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "device_backup_states",
                schema: "backup",
                columns: table => new
                {
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastContactAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastProtocolVersion = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_backup_states", x => x.DeviceId);
                });

            migrationBuilder.CreateTable(
                name: "backup_runs",
                schema: "backup",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceRootNodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobRevision = table.Column<int>(type: "integer", nullable: false),
                    DeleteModeSnapshot = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PlanPhase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ProtocolVersion = table.Column<int>(type: "integer", nullable: false),
                    DeclaredBatchCount = table.Column<int>(type: "integer", nullable: true),
                    DeclaredEntryCount = table.Column<int>(type: "integer", nullable: true),
                    DeclaredDeletionCount = table.Column<int>(type: "integer", nullable: true),
                    QuotaReservationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReservedBytes = table.Column<long>(type: "bigint", nullable: false),
                    LinkLeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UploadsActivatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MassDeletionDecision = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    PendingDeletionId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceActiveFilesAtClose = table.Column<string>(type: "jsonb", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastActivityAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndReason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CleanupCompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Stats = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_runs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_backup_runs_backup_jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "backup",
                        principalTable: "backup_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_sources",
                schema: "backup",
                columns: table => new
                {
                    NormalizedName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ClientPath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    Filters = table.Column<string>(type: "jsonb", nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceRootNodeId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_sources", x => new { x.JobId, x.NormalizedName });
                    table.ForeignKey(
                        name: "FK_job_sources_backup_jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "backup",
                        principalTable: "backup_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "backup_run_batches",
                schema: "backup",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestHash = table.Column<string>(type: "char(64)", nullable: false),
                    EntryCount = table.Column<int>(type: "integer", nullable: false),
                    DeletionCount = table.Column<int>(type: "integer", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Response = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_run_batches", x => new { x.RunId, x.BatchId });
                    table.ForeignKey(
                        name: "FK_backup_run_batches_backup_runs_RunId",
                        column: x => x.RunId,
                        principalSchema: "backup",
                        principalTable: "backup_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "backup_run_entries",
                schema: "backup",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Seq = table.Column<long>(type: "bigint", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SourceName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RelativePath = table.Column<string>(type: "text", nullable: false),
                    NormalizedKey = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    Size = table.Column<long>(type: "bigint", nullable: true),
                    SourceMTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Sha256 = table.Column<string>(type: "char(64)", nullable: true),
                    Classification = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    UploadId = table.Column<string>(type: "text", nullable: true),
                    ReservedShareBytes = table.Column<long>(type: "bigint", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NodeId = table.Column<Guid>(type: "uuid", nullable: true),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_run_entries", x => new { x.RunId, x.EntryId });
                    table.ForeignKey(
                        name: "FK_backup_run_entries_backup_runs_RunId",
                        column: x => x.RunId,
                        principalSchema: "backup",
                        principalTable: "backup_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pending_deletions",
                schema: "backup",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    FileCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_deletions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_pending_deletions_backup_jobs_JobId",
                        column: x => x.JobId,
                        principalSchema: "backup",
                        principalTable: "backup_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_pending_deletions_backup_runs_RunId",
                        column: x => x.RunId,
                        principalSchema: "backup",
                        principalTable: "backup_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "run_issues",
                schema: "backup",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Seq = table.Column<int>(type: "integer", nullable: false),
                    SourceName = table.Column<string>(type: "text", nullable: false),
                    RelativePath = table.Column<string>(type: "text", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Severity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Detail = table.Column<string>(type: "text", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_run_issues", x => new { x.RunId, x.Seq });
                    table.ForeignKey(
                        name: "FK_run_issues_backup_runs_RunId",
                        column: x => x.RunId,
                        principalSchema: "backup",
                        principalTable: "backup_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pending_deletion_items",
                schema: "backup",
                columns: table => new
                {
                    PendingDeletionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Seq = table.Column<int>(type: "integer", nullable: false),
                    NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceName = table.Column<string>(type: "text", nullable: false),
                    RelativePath = table.Column<string>(type: "text", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_deletion_items", x => new { x.PendingDeletionId, x.Seq });
                    table.ForeignKey(
                        name: "FK_pending_deletion_items_pending_deletions_PendingDeletionId",
                        column: x => x.PendingDeletionId,
                        principalSchema: "backup",
                        principalTable: "pending_deletions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_backup_jobs_DeviceId_DeletedAt",
                schema: "backup",
                table: "backup_jobs",
                columns: new[] { "DeviceId", "DeletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_jobs_OwnerUserId",
                schema: "backup",
                table: "backup_jobs",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "UX_backup_jobs_DeviceId_NormalizedName",
                schema: "backup",
                table: "backup_jobs",
                columns: new[] { "DeviceId", "NormalizedName" },
                unique: true,
                filter: "\"DeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_backup_maintenance_runs_Kind_StartedAt",
                schema: "backup",
                table: "backup_maintenance_runs",
                columns: new[] { "Kind", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_run_entries_RunId_State_Seq",
                schema: "backup",
                table: "backup_run_entries",
                columns: new[] { "RunId", "State", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_run_entries_UploadId",
                schema: "backup",
                table: "backup_run_entries",
                column: "UploadId",
                filter: "\"UploadId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_backup_run_entries_RunId_NormalizedKey",
                schema: "backup",
                table: "backup_run_entries",
                columns: new[] { "RunId", "NormalizedKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_backup_runs_DeviceId_StartedAt",
                schema: "backup",
                table: "backup_runs",
                columns: new[] { "DeviceId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_runs_JobId_StartedAt",
                schema: "backup",
                table: "backup_runs",
                columns: new[] { "JobId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_runs_State_LastActivityAt",
                schema: "backup",
                table: "backup_runs",
                columns: new[] { "State", "LastActivityAt" });

            migrationBuilder.CreateIndex(
                name: "UX_backup_runs_JobId_Active",
                schema: "backup",
                table: "backup_runs",
                column: "JobId",
                unique: true,
                filter: "\"State\" IN ('Planning','Uploading')");

            migrationBuilder.CreateIndex(
                name: "UX_job_sources_DeviceRootNodeId_NormalizedName",
                schema: "backup",
                table: "job_sources",
                columns: new[] { "DeviceRootNodeId", "NormalizedName" },
                unique: true,
                filter: "\"Active\"");

            migrationBuilder.CreateIndex(
                name: "IX_pending_deletions_RunId",
                schema: "backup",
                table: "pending_deletions",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_pending_deletions_State_ExpiresAt",
                schema: "backup",
                table: "pending_deletions",
                columns: new[] { "State", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "UX_pending_deletions_JobId_Pending",
                schema: "backup",
                table: "pending_deletions",
                column: "JobId",
                unique: true,
                filter: "\"State\" = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backup_maintenance_runs",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "backup_run_batches",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "backup_run_entries",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "device_backup_states",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "job_sources",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "pending_deletion_items",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "run_issues",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "pending_deletions",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "backup_runs",
                schema: "backup");

            migrationBuilder.DropTable(
                name: "backup_jobs",
                schema: "backup");
        }
    }
}

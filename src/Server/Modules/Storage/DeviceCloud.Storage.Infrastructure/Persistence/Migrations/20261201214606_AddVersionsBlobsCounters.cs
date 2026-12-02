using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Storage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVersionsBlobsCounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "blobs",
                schema: "storage",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    ReservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StoredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RefCount = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OrphanedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletingSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EncryptionInfo = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_blobs", x => x.Hash);
                    table.CheckConstraint("ck_blobs_refcount", "\"RefCount\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "node_versioning_overrides",
                schema: "storage",
                columns: table => new
                {
                    NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersioningEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    MaxVersions = table.Column<int>(type: "integer", nullable: true),
                    MaxAgeDays = table.Column<int>(type: "integer", nullable: true),
                    SetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SetByType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SetById = table.Column<Guid>(type: "uuid", nullable: false),
                    SetByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_node_versioning_overrides", x => x.NodeId);
                    table.ForeignKey(
                        name: "FK_node_versioning_overrides_nodes_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "storage",
                        principalTable: "nodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "usage_counters",
                schema: "storage",
                columns: table => new
                {
                    ScopeType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ScopeId = table.Column<Guid>(type: "uuid", nullable: false),
                    UsedBytes = table.Column<long>(type: "bigint", nullable: false),
                    WarnedThreshold = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usage_counters", x => new { x.ScopeType, x.ScopeId });
                    table.CheckConstraint("ck_usage_counters_used", "\"UsedBytes\" >= 0");
                    table.CheckConstraint("ck_usage_counters_warned", "\"WarnedThreshold\" IS NULL OR \"WarnedThreshold\" IN (80, 100)");
                });

            migrationBuilder.CreateTable(
                name: "user_quotas",
                schema: "storage",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuotaBytes = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_quotas", x => x.UserId);
                    table.CheckConstraint("ck_user_quotas_quota", "\"QuotaBytes\" IS NULL OR \"QuotaBytes\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "file_versions",
                schema: "storage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    BlobHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    SourceMTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UploadedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UploadedByType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    UploadedById = table.Column<Guid>(type: "uuid", nullable: false),
                    UploadedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsCurrent = table.Column<bool>(type: "boolean", nullable: false),
                    SupersededAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RestoredFromVersionId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_file_versions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_file_versions_blobs_BlobHash",
                        column: x => x.BlobHash,
                        principalSchema: "storage",
                        principalTable: "blobs",
                        principalColumn: "Hash",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_file_versions_nodes_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "storage",
                        principalTable: "nodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_blobs_DeletingSince",
                schema: "storage",
                table: "blobs",
                column: "DeletingSince",
                filter: "\"State\" = 'Deleting'");

            migrationBuilder.CreateIndex(
                name: "IX_blobs_OrphanedAt",
                schema: "storage",
                table: "blobs",
                column: "OrphanedAt",
                filter: "\"OrphanedAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_blobs_ReservedAt",
                schema: "storage",
                table: "blobs",
                column: "ReservedAt",
                filter: "\"State\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_file_versions_BlobHash",
                schema: "storage",
                table: "file_versions",
                column: "BlobHash");

            migrationBuilder.CreateIndex(
                name: "IX_file_versions_UploadedByUserId",
                schema: "storage",
                table: "file_versions",
                column: "UploadedByUserId");

            migrationBuilder.CreateIndex(
                name: "ux_file_versions_current",
                schema: "storage",
                table: "file_versions",
                column: "NodeId",
                unique: true,
                filter: "\"IsCurrent\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "file_versions",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "node_versioning_overrides",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "usage_counters",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "user_quotas",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "blobs",
                schema: "storage");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Storage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialStorageTree : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "storage");

            migrationBuilder.CreateTable(
                name: "spaces",
                schema: "storage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false, collation: "C"),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RootNodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuotaBytes = table.Column<long>(type: "bigint", nullable: true),
                    VersioningEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    MaxVersions = table.Column<int>(type: "integer", nullable: true),
                    MaxAgeDays = table.Column<int>(type: "integer", nullable: true),
                    TrashDays = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OwnerInactiveSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_spaces", x => x.Id);
                    table.CheckConstraint("ck_spaces_quota", "\"QuotaBytes\" IS NULL OR \"QuotaBytes\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "nodes",
                schema: "storage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false, collation: "C"),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TrashedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TrashedByType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    TrashedById = table.Column<Guid>(type: "uuid", nullable: true),
                    TrashedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    TrashRootId = table.Column<Guid>(type: "uuid", nullable: true),
                    PurgeStartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nodes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_nodes_nodes_ParentId",
                        column: x => x.ParentId,
                        principalSchema: "storage",
                        principalTable: "nodes",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_nodes_spaces_SpaceId",
                        column: x => x.SpaceId,
                        principalSchema: "storage",
                        principalTable: "spaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "node_closure",
                schema: "storage",
                columns: table => new
                {
                    AncestorId = table.Column<Guid>(type: "uuid", nullable: false),
                    DescendantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Depth = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_node_closure", x => new { x.AncestorId, x.DescendantId });
                    table.ForeignKey(
                        name: "FK_node_closure_nodes_AncestorId",
                        column: x => x.AncestorId,
                        principalSchema: "storage",
                        principalTable: "nodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_node_closure_nodes_DescendantId",
                        column: x => x.DescendantId,
                        principalSchema: "storage",
                        principalTable: "nodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_node_closure_DescendantId_Depth",
                schema: "storage",
                table: "node_closure",
                columns: new[] { "DescendantId", "Depth" });

            migrationBuilder.CreateIndex(
                name: "IX_nodes_DeviceId",
                schema: "storage",
                table: "nodes",
                column: "DeviceId",
                filter: "\"DeviceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_nodes_TrashRootId",
                schema: "storage",
                table: "nodes",
                column: "TrashRootId",
                filter: "\"TrashRootId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_nodes_active_device_root",
                schema: "storage",
                table: "nodes",
                columns: new[] { "SpaceId", "DeviceId" },
                unique: true,
                filter: "\"Kind\" = 'DeviceRoot' AND \"State\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "ux_nodes_active_parent_name",
                schema: "storage",
                table: "nodes",
                columns: new[] { "ParentId", "NormalizedName" },
                unique: true,
                filter: "\"State\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "ux_nodes_space_root",
                schema: "storage",
                table: "nodes",
                column: "SpaceId",
                unique: true,
                filter: "\"ParentId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_spaces_normalized_name",
                schema: "storage",
                table: "spaces",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_spaces_personal_owner",
                schema: "storage",
                table: "spaces",
                column: "OwnerUserId",
                unique: true,
                filter: "\"Kind\" = 'Personal'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "node_closure",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "nodes",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "spaces",
                schema: "storage");
        }
    }
}

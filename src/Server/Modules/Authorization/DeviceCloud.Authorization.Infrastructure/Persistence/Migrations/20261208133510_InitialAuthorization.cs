using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Authorization.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialAuthorization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "authorization");

            migrationBuilder.CreateTable(
                name: "admin_assignments",
                schema: "authorization",
                columns: table => new
                {
                    AdminUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AssignedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_admin_assignments", x => new { x.AdminUserId, x.TargetType, x.TargetId });
                });

            migrationBuilder.CreateTable(
                name: "node_acls",
                schema: "authorization",
                columns: table => new
                {
                    NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    InheritanceCut = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_node_acls", x => x.NodeId);
                });

            migrationBuilder.CreateTable(
                name: "user_groups",
                schema: "authorization",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                    ManagedByAdminUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_groups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "aces",
                schema: "authorization",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PrincipalType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    Allow = table.Column<int>(type: "integer", nullable: false),
                    Deny = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_aces", x => x.Id);
                    table.CheckConstraint("ck_aces_masks", "(\"Allow\" & \"Deny\") = 0 AND (\"Allow\" | \"Deny\") <> 0 AND \"Allow\" >= 0 AND \"Deny\" >= 0 AND (\"Allow\" | \"Deny\") < 1024");
                    table.CheckConstraint("ck_aces_principal", "(\"PrincipalType\" = 'User' AND \"UserId\" IS NOT NULL AND \"GroupId\" IS NULL) OR (\"PrincipalType\" = 'Group' AND \"GroupId\" IS NOT NULL AND \"UserId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_aces_node_acls_NodeId",
                        column: x => x.NodeId,
                        principalSchema: "authorization",
                        principalTable: "node_acls",
                        principalColumn: "NodeId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_aces_user_groups_GroupId",
                        column: x => x.GroupId,
                        principalSchema: "authorization",
                        principalTable: "user_groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "group_members",
                schema: "authorization",
                columns: table => new
                {
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AddedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_group_members", x => new { x.GroupId, x.UserId });
                    table.ForeignKey(
                        name: "FK_group_members_user_groups_GroupId",
                        column: x => x.GroupId,
                        principalSchema: "authorization",
                        principalTable: "user_groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_aces_GroupId",
                schema: "authorization",
                table: "aces",
                column: "GroupId",
                filter: "\"GroupId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_aces_UserId",
                schema: "authorization",
                table: "aces",
                column: "UserId",
                filter: "\"UserId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_aces_node_group",
                schema: "authorization",
                table: "aces",
                columns: new[] { "NodeId", "GroupId" },
                unique: true,
                filter: "\"GroupId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_aces_node_user",
                schema: "authorization",
                table: "aces",
                columns: new[] { "NodeId", "UserId" },
                unique: true,
                filter: "\"UserId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_admin_assignments_TargetType_TargetId",
                schema: "authorization",
                table: "admin_assignments",
                columns: new[] { "TargetType", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_group_members_UserId",
                schema: "authorization",
                table: "group_members",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_node_acls_SpaceId",
                schema: "authorization",
                table: "node_acls",
                column: "SpaceId");

            migrationBuilder.CreateIndex(
                name: "IX_user_groups_ManagedByAdminUserId",
                schema: "authorization",
                table: "user_groups",
                column: "ManagedByAdminUserId",
                filter: "\"ManagedByAdminUserId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_user_groups_normalized_name",
                schema: "authorization",
                table: "user_groups",
                column: "NormalizedName",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "aces",
                schema: "authorization");

            migrationBuilder.DropTable(
                name: "admin_assignments",
                schema: "authorization");

            migrationBuilder.DropTable(
                name: "group_members",
                schema: "authorization");

            migrationBuilder.DropTable(
                name: "node_acls",
                schema: "authorization");

            migrationBuilder.DropTable(
                name: "user_groups",
                schema: "authorization");
        }
    }
}

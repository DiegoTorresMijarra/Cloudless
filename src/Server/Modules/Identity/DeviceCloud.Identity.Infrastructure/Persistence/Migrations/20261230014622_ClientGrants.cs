using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Identity.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClientGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RequireOutOfBandApproval",
                schema: "identity",
                table: "tokens",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // U3: an ai Token requires out of band approval by default, the ones issued before this column too.
            migrationBuilder.Sql("""UPDATE identity.tokens SET "RequireOutOfBandApproval" = TRUE WHERE "Kind" = 'Ai';""");

            migrationBuilder.CreateTable(
                name: "client_grants",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClientId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    GrantedScopes = table.Column<string[]>(type: "text[]", nullable: false),
                    RequireOutOfBandApproval = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ScopeActions = table.Column<string[]>(type: "text[]", nullable: false),
                    ScopeNodeIds = table.Column<Guid[]>(type: "uuid[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_client_grants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_client_grants_users_UserId",
                        column: x => x.UserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_client_grants_ClientId",
                schema: "identity",
                table: "client_grants",
                column: "ClientId");

            migrationBuilder.CreateIndex(
                name: "ux_client_grants_live",
                schema: "identity",
                table: "client_grants",
                columns: new[] { "UserId", "ClientId" },
                unique: true,
                filter: "\"RevokedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "client_grants",
                schema: "identity");

            migrationBuilder.DropColumn(
                name: "RequireOutOfBandApproval",
                schema: "identity",
                table: "tokens");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Identity.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PasswordResetNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ChangedAt",
                schema: "identity",
                table: "user_credentials",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "password_reset_notices",
                schema: "identity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvitationId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AcknowledgedSessionId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_password_reset_notices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_password_reset_notices_invitations_InvitationId",
                        column: x => x.InvitationId,
                        principalSchema: "identity",
                        principalTable: "invitations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_password_reset_notices_users_IssuedByUserId",
                        column: x => x.IssuedByUserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_password_reset_notices_users_UserId",
                        column: x => x.UserId,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_password_reset_notices_InvitationId",
                schema: "identity",
                table: "password_reset_notices",
                column: "InvitationId");

            migrationBuilder.CreateIndex(
                name: "IX_password_reset_notices_IssuedByUserId",
                schema: "identity",
                table: "password_reset_notices",
                column: "IssuedByUserId");

            migrationBuilder.CreateIndex(
                name: "ix_password_reset_notices_user_acknowledged",
                schema: "identity",
                table: "password_reset_notices",
                columns: new[] { "UserId", "AcknowledgedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "password_reset_notices",
                schema: "identity");

            migrationBuilder.DropColumn(
                name: "ChangedAt",
                schema: "identity",
                table: "user_credentials");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Ingest.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InteractiveUploads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Sha256",
                schema: "ingest",
                table: "uploads",
                type: "char(64)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "char(64)");

            migrationBuilder.AlterColumn<Guid>(
                name: "DeviceId",
                schema: "ingest",
                table: "uploads",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "ComputedSha256",
                schema: "ingest",
                table: "uploads",
                type: "char(64)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FinalName",
                schema: "ingest",
                table: "uploads",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCurrent",
                schema: "ingest",
                table: "uploads",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                schema: "ingest",
                table: "uploads",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Backup");

            migrationBuilder.AddColumn<string>(
                name: "NamePolicy",
                schema: "ingest",
                table: "uploads",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_uploads_UserId_Kind_State",
                schema: "ingest",
                table: "uploads",
                columns: new[] { "UserId", "Kind", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Without the Kind column they would become backup rows of an empty Device.
            migrationBuilder.Sql("DELETE FROM ingest.uploads WHERE \"Kind\" = 'Interactive';");

            migrationBuilder.DropIndex(
                name: "IX_uploads_UserId_Kind_State",
                schema: "ingest",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "ComputedSha256",
                schema: "ingest",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "FinalName",
                schema: "ingest",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "IsCurrent",
                schema: "ingest",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "Kind",
                schema: "ingest",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "NamePolicy",
                schema: "ingest",
                table: "uploads");

            migrationBuilder.AlterColumn<string>(
                name: "Sha256",
                schema: "ingest",
                table: "uploads",
                type: "char(64)",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "char(64)",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "DeviceId",
                schema: "ingest",
                table: "uploads",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Storage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFileVersionIdempotencyKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                schema: "storage",
                table: "file_versions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "deleted_idempotency_keys",
                schema: "storage",
                columns: table => new
                {
                    IdempotencyKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    VersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deleted_idempotency_keys", x => x.IdempotencyKey);
                });

            migrationBuilder.CreateIndex(
                name: "ux_file_versions_idempotency_key",
                schema: "storage",
                table: "file_versions",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            // Whatever deletes a keyed Version (retention, purge of the trash, removal of a Space) leaves its key behind, so a repeated
            // finalization does not create again what was deleted. A cascade from the Node fires it while the Node is already gone.
            migrationBuilder.Sql("""
                CREATE FUNCTION storage.keep_idempotency_key() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO storage.deleted_idempotency_keys ("IdempotencyKey", "VersionId", "NodeId", "FileName")
                    VALUES (OLD."IdempotencyKey", OLD."Id", OLD."NodeId",
                            COALESCE((SELECT n."Name" FROM storage.nodes n WHERE n."Id" = OLD."NodeId"), ''))
                    ON CONFLICT ("IdempotencyKey") DO NOTHING;
                    RETURN OLD;
                END $$;
                CREATE TRIGGER tr_file_versions_keep_idempotency_key BEFORE DELETE ON storage.file_versions
                    FOR EACH ROW WHEN (OLD."IdempotencyKey" IS NOT NULL) EXECUTE FUNCTION storage.keep_idempotency_key();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER tr_file_versions_keep_idempotency_key ON storage.file_versions;
                DROP FUNCTION storage.keep_idempotency_key();
                """);

            migrationBuilder.DropTable(
                name: "deleted_idempotency_keys",
                schema: "storage");

            migrationBuilder.DropIndex(
                name: "ux_file_versions_idempotency_key",
                schema: "storage",
                table: "file_versions");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                schema: "storage",
                table: "file_versions");
        }
    }
}

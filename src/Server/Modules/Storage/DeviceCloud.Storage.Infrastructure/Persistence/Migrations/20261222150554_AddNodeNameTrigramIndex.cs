using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Storage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNodeNameTrigramIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

            migrationBuilder.CreateIndex(
                name: "ix_nodes_name_trgm",
                schema: "storage",
                table: "nodes",
                column: "NormalizedName",
                filter: "\"State\" = 'Active'")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_nodes_name_trgm",
                schema: "storage",
                table: "nodes");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
        }
    }
}

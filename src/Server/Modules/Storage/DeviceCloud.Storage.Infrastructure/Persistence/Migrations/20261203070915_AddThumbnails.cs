using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Storage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddThumbnails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "thumbnail_tasks",
                schema: "storage",
                columns: table => new
                {
                    BlobHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LeasedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_thumbnail_tasks", x => x.BlobHash);
                    table.ForeignKey(
                        name: "FK_thumbnail_tasks_blobs_BlobHash",
                        column: x => x.BlobHash,
                        principalSchema: "storage",
                        principalTable: "blobs",
                        principalColumn: "Hash",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "thumbnails",
                schema: "storage",
                columns: table => new
                {
                    BlobHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Size = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    ThumbBlobHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_thumbnails", x => new { x.BlobHash, x.Size });
                    table.ForeignKey(
                        name: "FK_thumbnails_blobs_BlobHash",
                        column: x => x.BlobHash,
                        principalSchema: "storage",
                        principalTable: "blobs",
                        principalColumn: "Hash",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_thumbnails_blobs_ThumbBlobHash",
                        column: x => x.ThumbBlobHash,
                        principalSchema: "storage",
                        principalTable: "blobs",
                        principalColumn: "Hash",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_thumbnail_tasks_Status_NextAttemptAt",
                schema: "storage",
                table: "thumbnail_tasks",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_thumbnails_ThumbBlobHash",
                schema: "storage",
                table: "thumbnails",
                column: "ThumbBlobHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "thumbnail_tasks",
                schema: "storage");

            migrationBuilder.DropTable(
                name: "thumbnails",
                schema: "storage");
        }
    }
}

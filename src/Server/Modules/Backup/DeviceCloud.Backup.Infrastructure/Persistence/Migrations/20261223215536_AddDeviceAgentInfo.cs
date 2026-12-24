using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Backup.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceAgentInfo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "LastProtocolVersion",
                schema: "backup",
                table: "device_backup_states",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "LastContactAt",
                schema: "backup",
                table: "device_backup_states",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<string>(
                name: "AgentArch",
                schema: "backup",
                table: "device_backup_states",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AgentOs",
                schema: "backup",
                table: "device_backup_states",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AgentProduct",
                schema: "backup",
                table: "device_backup_states",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AgentReportedAt",
                schema: "backup",
                table: "device_backup_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AgentVersion",
                schema: "backup",
                table: "device_backup_states",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastProtocolRejectedAt",
                schema: "backup",
                table: "device_backup_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastRejectedProtocolVersion",
                schema: "backup",
                table: "device_backup_states",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AgentArch",
                schema: "backup",
                table: "device_backup_states");

            migrationBuilder.DropColumn(
                name: "AgentOs",
                schema: "backup",
                table: "device_backup_states");

            migrationBuilder.DropColumn(
                name: "AgentProduct",
                schema: "backup",
                table: "device_backup_states");

            migrationBuilder.DropColumn(
                name: "AgentReportedAt",
                schema: "backup",
                table: "device_backup_states");

            migrationBuilder.DropColumn(
                name: "AgentVersion",
                schema: "backup",
                table: "device_backup_states");

            migrationBuilder.DropColumn(
                name: "LastProtocolRejectedAt",
                schema: "backup",
                table: "device_backup_states");

            migrationBuilder.DropColumn(
                name: "LastRejectedProtocolVersion",
                schema: "backup",
                table: "device_backup_states");

            migrationBuilder.AlterColumn<int>(
                name: "LastProtocolVersion",
                schema: "backup",
                table: "device_backup_states",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "LastContactAt",
                schema: "backup",
                table: "device_backup_states",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);
        }
    }
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeviceCloud.Audit.Infrastructure.Persistence.Migrations;

/// <summary>Index of <c>?approvalId=</c> (issue 0267). An expression index, which the model of EF cannot express.</summary>
[DbContext(typeof(AuditDbContext))]
[Migration("20261230120000_AuditApprovalIdIndex")]
public partial class AuditApprovalIdIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        """
        CREATE INDEX "IX_audit_entries_ApprovalId" ON audit.audit_entries (("Details"->'data'->>'approvalId'), "At" DESC, "Id" DESC)
            WHERE ("Details"->'data'->>'approvalId') IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP INDEX audit."IX_audit_entries_ApprovalId";""");
}

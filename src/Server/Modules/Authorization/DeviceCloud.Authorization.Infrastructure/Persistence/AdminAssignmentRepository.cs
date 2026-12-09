using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Infrastructure.Persistence;

/// <summary><see cref="IAdminAssignmentRepository"/> in plain SQL. Last in the lock order of authorization.md 7.10.</summary>
internal sealed class AdminAssignmentRepository(AuthorizationDbContext db, TimeProvider time) : IAdminAssignmentRepository
{
    /// <summary>Quoted: <c>authorization</c> is a reserved word in PostgreSQL.</summary>
    private const string Schema = "\"" + AuthorizationDbContext.Schema + "\"";

    public async Task<bool> ExistsAsync(Guid admin, AssignmentTarget target, CancellationToken ct) =>
        (await Sql.QueryAsync(db,
            $"SELECT 1 FROM {Schema}.admin_assignments WHERE \"AdminUserId\" = @admin AND \"TargetType\" = @type AND \"TargetId\" = @target",
            r => r.GetInt32(0), ct, ("admin", admin), ("type", target.Type.ToString()), ("target", target.Id))).Count > 0;

    public async Task<AdminScope> GetScopeAsync(Guid admin, CancellationToken ct)
    {
        var rows = await Sql.QueryAsync(db,
            $"SELECT \"TargetType\", \"TargetId\" FROM {Schema}.admin_assignments WHERE \"AdminUserId\" = @admin ORDER BY \"TargetId\"",
            r => (Type: Enum.Parse<AdminTargetType>(r.GetString(0)), Id: r.GetGuid(1)), ct, ("admin", admin));
        if (rows.Count == 0) return AdminScope.Empty;
        return new AdminScope(
            rows.Where(r => r.Type == AdminTargetType.Space).Select(r => r.Id).ToList(),
            rows.Where(r => r.Type == AdminTargetType.User).Select(r => r.Id).ToList());
    }

    public async Task<IReadOnlyList<Guid>> ListAdminsOfAsync(AssignmentTarget target, CancellationToken ct) =>
        await Sql.QueryAsync(db,
            $"SELECT \"AdminUserId\" FROM {Schema}.admin_assignments WHERE \"TargetType\" = @type AND \"TargetId\" = @target ORDER BY \"AdminUserId\"",
            r => r.GetGuid(0), ct, ("type", target.Type.ToString()), ("target", target.Id));

    public async Task<IReadOnlyList<StoredAssignment>> ListAsync(Guid admin, CancellationToken ct) =>
        await Sql.QueryAsync(db,
            $"SELECT \"TargetType\", \"TargetId\", \"AssignedAt\", \"Origin\" FROM {Schema}.admin_assignments WHERE \"AdminUserId\" = @admin ORDER BY \"TargetType\", \"TargetId\"",
            r => new StoredAssignment(Enum.Parse<AdminTargetType>(r.GetString(0)), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2), Enum.Parse<AdminAssignmentOrigin>(r.GetString(3))),
            ct, ("admin", admin));

    public async Task<IReadOnlyList<AssignmentRow>> ListPageAsync(AssignmentRow? after, int take, CancellationToken ct) =>
        after is null
            ? await Sql.QueryAsync(db,
                $"SELECT \"AdminUserId\", \"TargetType\", \"TargetId\" FROM {Schema}.admin_assignments ORDER BY \"AdminUserId\", \"TargetType\", \"TargetId\" LIMIT @take",
                ReadRow, ct, ("take", take))
            : await Sql.QueryAsync(db,
                $"SELECT \"AdminUserId\", \"TargetType\", \"TargetId\" FROM {Schema}.admin_assignments WHERE (\"AdminUserId\", \"TargetType\", \"TargetId\") > (@admin, @type, @target) ORDER BY \"AdminUserId\", \"TargetType\", \"TargetId\" LIMIT @take",
                ReadRow, ct, ("admin", after.AdminUserId), ("type", after.TargetType.ToString()), ("target", after.TargetId), ("take", take));

    private static AssignmentRow ReadRow(System.Data.Common.DbDataReader r) => new(r.GetGuid(0), Enum.Parse<AdminTargetType>(r.GetString(1)), r.GetGuid(2));

    public async Task<IReadOnlyList<TargetAdminRow>> ListByTargetAsync(AssignmentTarget target, CancellationToken ct) =>
        await Sql.QueryAsync(db,
            $"SELECT \"AdminUserId\", \"Origin\" FROM {Schema}.admin_assignments WHERE \"TargetType\" = @type AND \"TargetId\" = @target ORDER BY \"AdminUserId\"",
            r => new TargetAdminRow(r.GetGuid(0), Enum.Parse<AdminAssignmentOrigin>(r.GetString(1))), ct, ("type", target.Type.ToString()), ("target", target.Id));

    public async Task<bool> AddAsync(AdminAssignment assignment, CancellationToken ct) =>
        await Sql.ExecuteAsync(db,
            $"""
            INSERT INTO {Schema}.admin_assignments ("AdminUserId", "TargetType", "TargetId", "AssignedAt", "AssignedByUserId", "Origin")
            VALUES (@admin, @type, @target, @at, @by, @origin)
            ON CONFLICT ("AdminUserId", "TargetType", "TargetId") DO NOTHING
            """,
            ct, ("admin", assignment.AdminUserId), ("type", assignment.TargetType.ToString()), ("target", assignment.TargetId),
            ("at", assignment.AssignedAt ?? time.GetUtcNow()), ("by", assignment.AssignedByUserId), ("origin", assignment.Origin.ToString())) > 0;

    public async Task<bool> RemoveAsync(Guid admin, AssignmentTarget target, CancellationToken ct) =>
        await Sql.ExecuteAsync(db,
            $"DELETE FROM {Schema}.admin_assignments WHERE \"AdminUserId\" = @admin AND \"TargetType\" = @type AND \"TargetId\" = @target",
            ct, ("admin", admin), ("type", target.Type.ToString()), ("target", target.Id)) > 0;

    public Task<int> RemoveAllOfAdminAsync(Guid admin, CancellationToken ct) =>
        Sql.ExecuteAsync(db, $"DELETE FROM {Schema}.admin_assignments WHERE \"AdminUserId\" = @admin", ct, ("admin", admin));

    public Task<int> RemoveAllForTargetAsync(AssignmentTarget target, CancellationToken ct) =>
        Sql.ExecuteAsync(db, $"DELETE FROM {Schema}.admin_assignments WHERE \"TargetType\" = @type AND \"TargetId\" = @target",
            ct, ("type", target.Type.ToString()), ("target", target.Id));
}

using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;

namespace DeviceCloud.Authorization.Infrastructure.Persistence;

/// <summary><see cref="IGroupRepository"/> in plain SQL. The optimistic token of a group is PostgreSQL's <c>xmin</c>.</summary>
internal sealed class GroupRepository(AuthorizationDbContext db) : IGroupRepository
{
    /// <summary>Quoted: <c>authorization</c> is a reserved word in PostgreSQL.</summary>
    private const string Schema = "\"" + AuthorizationDbContext.Schema + "\"";

    private const string Columns =
        "\"Id\", \"Name\", \"ManagedByAdminUserId\", \"CreatedAt\", \"CreatedByUserId\", xmin::text::bigint";

    public async Task<UserGroup?> GetAsync(Guid id, CancellationToken ct) => await ReadAsync(id, forUpdate: false, ct);

    public async Task<UserGroup?> LockForUpdateAsync(Guid id, CancellationToken ct)
    {
        Sql.RequireTransaction(db, nameof(LockForUpdateAsync));
        return await ReadAsync(id, forUpdate: true, ct);
    }

    public async Task<bool> LockForKeyShareAsync(Guid id, CancellationToken ct)
    {
        Sql.RequireTransaction(db, nameof(LockForKeyShareAsync));
        return (await Sql.QueryAsync(db, $"SELECT 1 FROM {Schema}.user_groups WHERE \"Id\" = @id FOR KEY SHARE",
            r => r.GetInt32(0), ct, ("id", id))).Count > 0;
    }

    public async Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) =>
        (await Sql.QueryAsync(db, $"SELECT 1 FROM {Schema}.user_groups WHERE \"NormalizedName\" = @name",
            r => r.GetInt32(0), ct, ("name", normalizedName))).Count > 0;

    public Task<IReadOnlyList<Guid>> ListGroupIdsOfUserAsync(Guid user, CancellationToken ct) =>
        GuidsAsync($"SELECT \"GroupId\" FROM {Schema}.group_members WHERE \"UserId\" = @user ORDER BY \"GroupId\"", ct, ("user", user));

    public Task<IReadOnlyList<Guid>> ListMembersAsync(Guid id, CancellationToken ct) =>
        GuidsAsync($"SELECT \"UserId\" FROM {Schema}.group_members WHERE \"GroupId\" = @id ORDER BY \"UserId\"", ct, ("id", id));

    public async Task<Page<GroupSummary>> ListAsync(GroupQuery query, CancellationToken ct)
    {
        var after = query.Page.Cursor is null ? Guid.Empty : Guid.Parse(query.Page.Cursor);
        var limit = Math.Max(1, query.Page.Limit);
        var rows = await Sql.QueryAsync(db,
            $"""
            SELECT g."Id", g."Name", g."ManagedByAdminUserId",
                   (SELECT count(*) FROM {Schema}.group_members m WHERE m."GroupId" = g."Id")::int, g."CreatedAt"
            FROM {Schema}.user_groups g
            WHERE g."Id" > @after AND (@managed::uuid IS NULL OR g."ManagedByAdminUserId" = @managed::uuid)
              AND (@q::text IS NULL OR strpos(g."NormalizedName", @q::text) > 0)
            ORDER BY g."Id"
            LIMIT @take
            """,
            r => new GroupSummary(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetInt32(3), r.GetFieldValue<DateTimeOffset>(4)),
            ct, ("after", after), ("managed", query.ManagedByAdminUserId), ("q", query.NameContains?.ToUpperInvariant()), ("take", limit + 1));
        var items = rows.Take(limit).ToList();
        return new Page<GroupSummary>(items, rows.Count > limit ? items[^1].Id.ToString() : null);
    }

    public async Task AddAsync(UserGroup group, CancellationToken ct)
    {
        if (group.CreatedAt is not { } at || group.CreatedByUserId is not { } by)
            throw new InvalidOperationException("A new group needs its creation audit: use UserGroup.Create(id, name, managedBy, createdBy, createdAt).");
        try
        {
            await Sql.ExecuteAsync(db,
                $"""
                INSERT INTO {Schema}.user_groups ("Id", "Name", "NormalizedName", "ManagedByAdminUserId", "CreatedAt", "CreatedByUserId")
                VALUES (@id, @name, @normalized, @managed, @at, @by)
                """,
                ct, ("id", group.Id), ("name", group.Name), ("normalized", group.NormalizedName), ("managed", group.ManagedByAdminUserId), ("at", at), ("by", by));
        }
        catch (Exception e) when (PersistenceErrors.IsUnique(e, AuthorizationDbContext.GroupNameIndex))
        {
            throw NameTaken();
        }
    }

    public async Task UpdateAsync(UserGroup group, CancellationToken ct)
    {
        int rows;
        try
        {
            rows = await Sql.ExecuteAsync(db,
                $"""
                UPDATE {Schema}.user_groups
                SET "Name" = @name, "NormalizedName" = @normalized, "ManagedByAdminUserId" = @managed
                WHERE "Id" = @id AND xmin::text::bigint = @version
                """,
                ct, ("id", group.Id), ("name", group.Name), ("normalized", group.NormalizedName), ("managed", group.ManagedByAdminUserId),
                ("version", (long)group.RowVersion));
        }
        catch (Exception e) when (PersistenceErrors.IsUnique(e, AuthorizationDbContext.GroupNameIndex))
        {
            throw NameTaken();
        }
        if (rows == 0)
            throw new AuthorizationConcurrencyException($"Group {group.Id} was changed or deleted by another transaction.");
    }

    public async Task<int> DeleteAsync(Guid id, CancellationToken ct)
    {
        // The count is taken in the same statement, before the cascade removes the members and the ACEs.
        var rows = await Sql.QueryAsync(db,
            $"""
            WITH counted AS (SELECT count(*)::int AS n FROM {Schema}.aces WHERE "GroupId" = @id),
                 removed AS (DELETE FROM {Schema}.user_groups WHERE "Id" = @id RETURNING 1)
            SELECT n FROM counted
            """,
            r => r.GetInt32(0), ct, ("id", id));
        return rows.Count == 0 ? 0 : rows[0];
    }

    public async Task<bool> AddMemberAsync(Guid id, Guid user, Guid by, DateTimeOffset at, CancellationToken ct) =>
        await Sql.ExecuteAsync(db,
            $"""
            INSERT INTO {Schema}.group_members ("GroupId", "UserId", "AddedAt", "AddedByUserId")
            VALUES (@id, @user, @at, @by)
            ON CONFLICT ("GroupId", "UserId") DO NOTHING
            """,
            ct, ("id", id), ("user", user), ("at", at), ("by", by)) > 0;

    public async Task<bool> RemoveMemberAsync(Guid id, Guid user, CancellationToken ct) =>
        await Sql.ExecuteAsync(db, $"DELETE FROM {Schema}.group_members WHERE \"GroupId\" = @id AND \"UserId\" = @user", ct, ("id", id), ("user", user)) > 0;

    public async Task<int> BumpAclVersionsAsync(Guid id, CancellationToken ct)
    {
        Sql.RequireTransaction(db, nameof(BumpAclVersionsAsync));
        // The locks are taken one by one in NodeId order (the order of 7.10) before the cascade removes the ACEs.
        var nodes = await GuidsAsync(
            $"""
            SELECT a."NodeId" FROM {Schema}.node_acls a
            WHERE a."NodeId" IN (SELECT "NodeId" FROM {Schema}.aces WHERE "GroupId" = @id)
            ORDER BY a."NodeId" FOR UPDATE
            """, ct, ("id", id));
        if (nodes.Count > 0)
            await Sql.ExecuteAsync(db, $"UPDATE {Schema}.node_acls SET \"Version\" = \"Version\" + 1 WHERE \"NodeId\" = ANY(@nodes)", ct, ("nodes", nodes.ToArray()));
        return nodes.Count;
    }

    public async Task<int> CountAcesAsync(Guid id, CancellationToken ct) =>
        await Sql.ScalarAsync<int>(db, $"SELECT count(*)::int FROM {Schema}.aces WHERE \"GroupId\" = @id", ct, ("id", id));

    private async Task<UserGroup?> ReadAsync(Guid id, bool forUpdate, CancellationToken ct)
    {
        var rows = await Sql.QueryAsync(db,
            $"SELECT {Columns} FROM {Schema}.user_groups WHERE \"Id\" = @id{(forUpdate ? " FOR UPDATE" : "")}",
            r => UserGroup.Rehydrate(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetFieldValue<DateTimeOffset>(3), r.GetGuid(4),
                (uint)r.GetInt64(5)),
            ct, ("id", id));
        return rows.Count == 0 ? null : rows[0];
    }

    private async Task<IReadOnlyList<Guid>> GuidsAsync(string sql, CancellationToken ct, params (string, object?)[] args) =>
        await Sql.QueryAsync(db, sql, r => r.GetGuid(0), ct, args);

    private static AuthorizationDomainException NameTaken() =>
        new(AuthorizationErrorCodes.GroupNameTaken, "A group with that name already exists.");
}

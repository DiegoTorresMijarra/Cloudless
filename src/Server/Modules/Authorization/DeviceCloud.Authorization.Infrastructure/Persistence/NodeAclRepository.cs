using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Runtime.CompilerServices;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Domain;
using Npgsql;

namespace DeviceCloud.Authorization.Infrastructure.Persistence;

/// <summary>
/// <see cref="INodeAclRepository"/> in plain SQL. Lock order inside a transaction (authorization.md 7.10): <c>node_acls</c> first, then
/// <c>aces</c>. No statement touches the tables of Storage or Identity.
/// </summary>
internal sealed class NodeAclRepository(AuthorizationDbContext db, TimeProvider time) : INodeAclRepository
{
    /// <summary>Quoted: <c>authorization</c> is a reserved word in PostgreSQL.</summary>
    private const string Schema = "\"" + AuthorizationDbContext.Schema + "\"";

    public async Task<NodeAcl?> GetAsync(Guid node, CancellationToken ct)
    {
        var rows = await Sql.QueryAsync(db,
            $"SELECT \"SpaceId\", \"InheritanceCut\", \"Version\", \"UpdatedAt\", \"UpdatedByUserId\" FROM {Schema}.node_acls WHERE \"NodeId\" = @node",
            r => (Space: r.GetGuid(0), Cut: r.GetBoolean(1), Version: r.GetInt64(2), At: r.GetFieldValue<DateTimeOffset>(3), By: r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4)),
            ct, ("node", node));
        if (rows.Count == 0) return null;
        var row = rows[0];
        return NodeAcl.Rehydrate(node, row.Space, row.Cut, row.Version, await LoadAcesAsync(node, ct), row.At, row.By);
    }

    public async Task<AclSlice> GetSliceAsync(IReadOnlyList<Guid> path, Guid user, IReadOnlyCollection<Guid> groups, CancellationToken ct)
    {
        if (path.Count == 0) return new AclSlice([]);
        var rows = await Sql.QueryAsync(db,
            $"""
            SELECT n."NodeId", n."InheritanceCut", a."PrincipalType", a."UserId", a."GroupId", a."Allow", a."Deny"
            FROM {Schema}.node_acls n
            LEFT JOIN {Schema}.aces a ON a."NodeId" = n."NodeId" AND (a."UserId" = @user OR a."GroupId" = ANY(@groups))
            WHERE n."NodeId" = ANY(@path) AND (n."InheritanceCut" OR a."Id" IS NOT NULL)
            """,
            r => (Node: r.GetGuid(0), Cut: r.GetBoolean(1), Ace: r.IsDBNull(2) ? null : ReadAce(r, 2)),
            ct, ("user", user), ("groups", groups.ToArray()), ("path", path.ToArray()));

        return ToSlice(path, rows);
    }

    public async Task<AclSlice> GetPathAcesAsync(IReadOnlyList<Guid> path, CancellationToken ct)
    {
        if (path.Count == 0) return new AclSlice([]);
        var rows = await Sql.QueryAsync(db,
            $"""
            SELECT n."NodeId", n."InheritanceCut", a."PrincipalType", a."UserId", a."GroupId", a."Allow", a."Deny"
            FROM {Schema}.node_acls n
            LEFT JOIN {Schema}.aces a ON a."NodeId" = n."NodeId"
            WHERE n."NodeId" = ANY(@path) AND (n."InheritanceCut" OR a."Id" IS NOT NULL)
            """,
            r => (Node: r.GetGuid(0), Cut: r.GetBoolean(1), Ace: r.IsDBNull(2) ? null : ReadAce(r, 2)),
            ct, ("path", path.ToArray()));
        return ToSlice(path, rows);
    }

    private static AclSlice ToSlice(IReadOnlyList<Guid> path, IEnumerable<(Guid Node, bool Cut, Ace? Ace)> rows)
    {
        var byNode = rows.GroupBy(r => r.Node).ToDictionary(g => g.Key);
        var nodes = new List<PathNode>();
        foreach (var id in path)
        {
            if (!byNode.TryGetValue(id, out var group)) continue;
            nodes.Add(new PathNode(id, group.First().Cut, group.Where(g => g.Ace is not null).Select(g => g.Ace!).ToList()));
        }
        return new AclSlice(nodes);
    }

    public async Task<NodeAcl> LockForUpdateAsync(Guid node, Guid space, CancellationToken ct)
    {
        Sql.RequireTransaction(db, nameof(LockForUpdateAsync));
        await Sql.ExecuteAsync(db,
            $"""
            INSERT INTO {Schema}.node_acls ("NodeId", "SpaceId", "InheritanceCut", "Version", "UpdatedAt", "UpdatedByUserId")
            VALUES (@node, @space, false, 0, @now, NULL)
            ON CONFLICT ("NodeId") DO NOTHING
            """,
            ct, ("node", node), ("space", space), ("now", time.GetUtcNow()));
        var rows = await Sql.QueryAsync(db,
            $"SELECT \"SpaceId\", \"InheritanceCut\", \"Version\", \"UpdatedAt\", \"UpdatedByUserId\" FROM {Schema}.node_acls WHERE \"NodeId\" = @node FOR UPDATE",
            r => (Space: r.GetGuid(0), Cut: r.GetBoolean(1), Version: r.GetInt64(2), At: r.GetFieldValue<DateTimeOffset>(3), By: r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4)),
            ct, ("node", node));
        var row = rows[0];
        return NodeAcl.Rehydrate(node, row.Space, row.Cut, row.Version, await LoadAcesAsync(node, ct), row.At, row.By);
    }

    public async Task SaveAsync(NodeAcl acl, CancellationToken ct)
    {
        Sql.RequireTransaction(db, nameof(SaveAsync));
        if (acl.IsEmpty)
        {
            // The row exists only while there is an ACE or the mark; the ACEs go with it (ON DELETE CASCADE).
            await Sql.ExecuteAsync(db, $"DELETE FROM {Schema}.node_acls WHERE \"NodeId\" = @node", ct, ("node", acl.NodeId));
            return;
        }
        if (acl.UpdatedAt is not { } at || acl.UpdatedByUserId is not { } by)
            throw new InvalidOperationException("A non-empty ACL must be stamped (NodeAcl.Stamp) before it is saved.");

        await Sql.ExecuteAsync(db,
            $"""
            INSERT INTO {Schema}.node_acls ("NodeId", "SpaceId", "InheritanceCut", "Version", "UpdatedAt", "UpdatedByUserId")
            VALUES (@node, @space, @cut, @version, @at, @by)
            ON CONFLICT ("NodeId") DO UPDATE SET
                "InheritanceCut" = EXCLUDED."InheritanceCut",
                "Version" = GREATEST(EXCLUDED."Version", {Schema}.node_acls."Version" + 1),
                "UpdatedAt" = EXCLUDED."UpdatedAt",
                "UpdatedByUserId" = EXCLUDED."UpdatedByUserId"
            """,
            ct, ("node", acl.NodeId), ("space", acl.SpaceId), ("cut", acl.InheritanceCut), ("version", acl.Version), ("at", at), ("by", by));

        var users = acl.Aces.Where(a => a.Principal.Type == AcePrincipalType.User).Select(a => a.Principal.Id).ToArray();
        var groups = acl.Aces.Where(a => a.Principal.Type == AcePrincipalType.Group).Select(a => a.Principal.Id).ToArray();
        await Sql.ExecuteAsync(db,
            $"""
            DELETE FROM {Schema}.aces
            WHERE "NodeId" = @node
              AND NOT (("UserId" IS NOT NULL AND "UserId" = ANY(@users)) OR ("GroupId" IS NOT NULL AND "GroupId" = ANY(@groups)))
            """,
            ct, ("node", acl.NodeId), ("users", users), ("groups", groups));

        foreach (var ace in acl.Aces)
        {
            var isUser = ace.Principal.Type == AcePrincipalType.User;
            var column = isUser ? "UserId" : "GroupId";
            var args = new (string, object?)[]
            {
                ("id", Guid.NewGuid()), ("node", acl.NodeId), ("type", ace.Principal.Type.ToString()), ("principal", ace.Principal.Id),
                ("allow", (int)ace.Allow), ("deny", (int)ace.Deny), ("at", at), ("by", by),
            };
            // A changed ACE keeps its creation audit; an unchanged one is not touched.
            try
            {
                await Sql.ExecuteAsync(db,
                    $"""
                    INSERT INTO {Schema}.aces ("Id", "NodeId", "PrincipalType", "{column}", "Allow", "Deny", "CreatedAt", "CreatedByUserId", "UpdatedAt", "UpdatedByUserId")
                    VALUES (@id, @node, @type, @principal, @allow, @deny, @at, @by, @at, @by)
                    ON CONFLICT ("NodeId", "{column}") WHERE "{column}" IS NOT NULL DO UPDATE SET
                        "Allow" = EXCLUDED."Allow", "Deny" = EXCLUDED."Deny", "UpdatedAt" = EXCLUDED."UpdatedAt", "UpdatedByUserId" = EXCLUDED."UpdatedByUserId"
                    WHERE {Schema}.aces."Allow" <> EXCLUDED."Allow" OR {Schema}.aces."Deny" <> EXCLUDED."Deny"
                    """,
                    ct, args);
            }
            catch (Exception e) when (PersistenceErrors.Postgres(e) is { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                // The group was deleted between the check and the insert (7.4): the FK is the last guard.
                throw new AuthorizationDomainException(AclErrors.PrincipalNotFound);
            }
        }
    }

    public Task<int> DeleteByNodesAsync(IReadOnlyCollection<Guid> nodes, CancellationToken ct) =>
        nodes.Count == 0
            ? Task.FromResult(0)
            : Sql.ExecuteAsync(db, $"DELETE FROM {Schema}.node_acls WHERE \"NodeId\" = ANY(@nodes)", ct, ("nodes", nodes.ToArray()));

    public async Task<IReadOnlyList<Guid>> ListNodeIdsBySpacePageAsync(Guid space, Guid? after, int take, CancellationToken ct) =>
        await Sql.QueryAsync(db,
            $"SELECT \"NodeId\" FROM {Schema}.node_acls WHERE \"SpaceId\" = @space AND (@after::uuid IS NULL OR \"NodeId\" > @after::uuid) ORDER BY \"NodeId\" LIMIT @take",
            r => r.GetGuid(0), ct, ("space", space), ("after", after), ("take", take));

    public Task<int> SetSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct) =>
        nodes.Count == 0
            ? Task.FromResult(0)
            : Sql.ExecuteAsync(db,
                $"""
                WITH locked AS (SELECT "NodeId" FROM {Schema}.node_acls WHERE "NodeId" = ANY(@nodes) AND "SpaceId" <> @space ORDER BY "NodeId" FOR UPDATE)
                UPDATE {Schema}.node_acls a SET "SpaceId" = @space FROM locked WHERE a."NodeId" = locked."NodeId"
                """,
                ct, ("space", space), ("nodes", nodes.ToArray()));

    public Task<int> DeleteByNodesInSpaceAsync(Guid space, IReadOnlyCollection<Guid> nodes, CancellationToken ct) =>
        nodes.Count == 0
            ? Task.FromResult(0)
            : Sql.ExecuteAsync(db, $"DELETE FROM {Schema}.node_acls WHERE \"NodeId\" = ANY(@nodes) AND \"SpaceId\" = @space", ct,
                ("space", space), ("nodes", nodes.ToArray()));

    public async Task<IReadOnlyList<Guid>> ListNodeIdsPageAsync(Guid? after, int take, CancellationToken ct) =>
        await Sql.QueryAsync(db,
            $"SELECT \"NodeId\" FROM {Schema}.node_acls WHERE (@after::uuid IS NULL OR \"NodeId\" > @after::uuid) ORDER BY \"NodeId\" LIMIT @take",
            r => r.GetGuid(0), ct, ("after", after), ("take", take));

    public async IAsyncEnumerable<Guid> ListNodeIdsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT \"NodeId\" FROM {Schema}.node_acls ORDER BY \"NodeId\"";
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                yield return reader.GetGuid(0);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public async Task<Page<SharedEntry>> ListSharedWithAsync(Guid user, IReadOnlyCollection<Guid> groups, PageRequest page, CancellationToken ct)
    {
        var after = page.Cursor is null ? Guid.Empty : Guid.Parse(page.Cursor);
        var limit = Math.Max(1, page.Limit);
        var rows = await Sql.QueryAsync(db,
            $"""
            SELECT DISTINCT n."NodeId", n."SpaceId"
            FROM {Schema}.aces a
            JOIN {Schema}.node_acls n ON n."NodeId" = a."NodeId"
            WHERE (a."UserId" = @user OR a."GroupId" = ANY(@groups))
              AND (a."Allow" & @read) <> 0
              AND n."NodeId" > @after
            ORDER BY n."NodeId"
            LIMIT @take
            """,
            r => new SharedEntry(r.GetGuid(0), r.GetGuid(1)),
            ct, ("user", user), ("groups", groups.ToArray()), ("read", (int)NodeActions.Read), ("after", after), ("take", limit + 1));
        var items = rows.Take(limit).ToList();
        return new Page<SharedEntry>(items, rows.Count > limit ? items[^1].NodeId.ToString() : null);
    }

    private async Task<List<Ace>> LoadAcesAsync(Guid node, CancellationToken ct) =>
        await Sql.QueryAsync(db,
            $"SELECT \"PrincipalType\", \"UserId\", \"GroupId\", \"Allow\", \"Deny\" FROM {Schema}.aces WHERE \"NodeId\" = @node ORDER BY \"Id\"",
            r => ReadAce(r, 0), ct, ("node", node));

    /// <summary>Reads PrincipalType, UserId, GroupId, Allow and Deny starting at <paramref name="first"/>.</summary>
    private static Ace ReadAce(System.Data.Common.DbDataReader r, int first)
    {
        var type = Enum.Parse<AcePrincipalType>(r.GetString(first));
        var principal = type == AcePrincipalType.User ? AcePrincipal.User(r.GetGuid(first + 1)) : AcePrincipal.Group(r.GetGuid(first + 2));
        return Ace.Create(principal, (NodeActions)r.GetInt32(first + 3), (NodeActions)r.GetInt32(first + 4));
    }
}

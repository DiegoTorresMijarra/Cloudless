using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Approvals.Infrastructure;

/// <summary>
/// <see cref="IApprovalRepository"/> over PostgreSQL. Nothing is left tracked: every change is one conditional statement,
/// so what a decision sees is always what the database holds.
/// </summary>
internal sealed class ApprovalRepository(ApprovalsDbContext db, TimeProvider time) : IApprovalRepository
{
    private IQueryable<ApprovalRequest> Requests => db.Requests.AsNoTracking();

    public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct) => Requests.SingleOrDefaultAsync(x => x.Id == id, ct);

    public Task<ApprovalRequest?> FindPendingDuplicateAsync(Guid credentialId, string operation, string paramsHash, CancellationToken ct) =>
        Requests.SingleOrDefaultAsync(x => x.RequesterCredentialId == credentialId && x.Operation == operation
                                           && x.ParamsHash == paramsHash && x.Status == ApprovalStatus.Pending, ct);

    public Task<int> CountPendingOfOperationAsync(Guid credentialId, string operation, CancellationToken ct) =>
        Requests.CountAsync(x => x.Status == ApprovalStatus.Pending && x.RequesterCredentialId == credentialId && x.Operation == operation, ct);

    public Task<int> CountUnsuccessfulOfOperationAsync(Guid credentialId, string operation, DateTimeOffset since, CancellationToken ct) =>
        Requests.CountAsync(x => (x.Status == ApprovalStatus.Cancelled || x.Status == ApprovalStatus.Rejected || x.Status == ApprovalStatus.Expired
            || x.Status == ApprovalStatus.Failed || x.Status == ApprovalStatus.Interrupted)
            && x.RequesterCredentialId == credentialId && x.Operation == operation && x.CreatedAt > since, ct);

    public Task<int> CountPendingAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct)
    {
        var pending = Requests.Where(x => x.Status == ApprovalStatus.Pending);
        if (credentialId is { } credential) pending = pending.Where(x => x.RequesterCredentialId == credential);
        if (ownerUserId is { } owner) pending = pending.Where(x => x.OwnerUserId == owner);
        return pending.CountAsync(ct);
    }

    public async Task<bool> TryAddAsync(ApprovalRequest request, CancellationToken ct)
    {
        var entry = db.Requests.Add(request);
        try
        {
            // Inside a transaction EF saves behind a savepoint, so a duplicate leaves the transaction usable.
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: ApprovalsDbContext.PendingDuplicateIndex,
        })
        {
            return false;
        }
        finally
        {
            entry.State = EntityState.Detached;
        }
    }

    public Task AcknowledgeAsync(Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Requests.Where(x => x.Id == id && x.DecidedBySuperadmin == true && x.OwnerAcknowledgedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.OwnerAcknowledgedAt, now), ct);

    public async Task<bool> TryTransitionAsync(Guid id, int expectedVersion, ApprovalTransition transition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transition);
        var target = db.Requests.Where(x => x.Id == id);
        if (transition.To is ApprovalStatus.Succeeded or ApprovalStatus.Failed)
        {
            // The result of an execution (approvals.md section 6.2, step 8): the interruption job may have changed the state
            // and the version in between, and the result must not be lost. Only the instance that executes it may close it.
            if (transition.ExecutingInstanceId is not { } executor)
                return false;
            target = target.Where(x => (x.Status == ApprovalStatus.Executing || x.Status == ApprovalStatus.Interrupted)
                                       && x.ExecutingInstanceId == executor);
        }
        else
        {
            target = target.Where(x => x.Version == expectedVersion && x.Status == transition.From);
            if (transition.To == ApprovalStatus.Expired)
                target = target.Where(x => x.ExpiresAt <= transition.At);
            else if (transition.From == ApprovalStatus.Pending)
                target = target.Where(x => x.ExpiresAt > transition.At);
        }

        var changed = await target.ExecuteUpdateAsync(s =>
        {
            s.SetProperty(x => x.Status, transition.To);
            s.SetProperty(x => x.Version, x => x.Version + 1);
            if (transition.DecidedAt is { } decidedAt) s.SetProperty(x => x.DecidedAt, decidedAt);
            if (transition.DecidedByUserId is { } decidedBy) s.SetProperty(x => x.DecidedByUserId, decidedBy);
            if (transition.DecidedSessionId is { } session) s.SetProperty(x => x.DecidedSessionId, session);
            if (transition.ExecutingSince is { } since) s.SetProperty(x => x.ExecutingSince, since);
            if (transition.ExecutingInstanceId is { } instance) s.SetProperty(x => x.ExecutingInstanceId, instance);
            if (transition.FinishedAt is { } finishedAt) s.SetProperty(x => x.FinishedAt, finishedAt);
            if (transition.ResultJson is { } result) s.SetProperty(x => x.ResultJson, result);
            if (transition.FailureCode is { } failure) s.SetProperty(x => x.FailureCode, failure);
            if (transition.DecidedBySuperadmin) s.SetProperty(x => x.DecidedBySuperadmin, true);
            if (transition.Reauthenticated) s.SetProperty(x => x.Reauthenticated, true);
        }, ct);
        return changed == 1;
    }

    private static readonly TimeSpan DecisionMargin = TimeSpan.FromSeconds(5);

    public async Task<ApprovalPage> ListAsync(ApprovalQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);
        var requests = Requests;
        if (query.OwnerUserId is { } owner) requests = requests.Where(x => x.OwnerUserId == owner);
        var after = query.After;
        // The split between pending and the rest is the one of the first page, so a request that leaves the pending group
        // afterwards is not listed twice.
        var snapshot = query.AsOf is null ? null : after?.Snapshot ?? query.AsOf;

        var items = new List<(ApprovalRequest Request, bool Pending)>(query.Limit + 1);
        var grouped = query.Status == ApprovalStatus.Pending || query.Status is null && query.AsOf is not null;
        if (grouped && after is null or { Pending: true })
        {
            var pending = requests.Where(x => x.Status == ApprovalStatus.Pending);
            if (query.AsOf is { } now) pending = pending.Where(x => x.ExpiresAt > now);
            if (after is not null)
                pending = pending.Where(x => EF.Functions.GreaterThan(ValueTuple.Create(x.ExpiresAt, x.Id), ValueTuple.Create(after.Key, after.Id)));
            var page = await pending.OrderBy(x => x.ExpiresAt).ThenBy(x => x.Id).Take(query.Limit + 1).ToListAsync(ct);
            items.AddRange(page.Select(x => (x, true)));
        }

        if (query.Status != ApprovalStatus.Pending && items.Count <= query.Limit)
        {
            var rest = requests;
            if (query.Status is { } status)
            {
                // A due request still stored as Pending belongs to Expired.
                rest = status == ApprovalStatus.Expired && query.AsOf is { } now
                    ? rest.Where(x => x.Status == status || x.Status == ApprovalStatus.Pending && x.ExpiresAt <= now)
                    : rest.Where(x => x.Status == status);
            }
            else if (snapshot is { } first)
            {
                // Out: what was pending at the first page. After it, the margin covers a decision dated just before that page and
                // committed after it: a request that has just changed may be missing, but never appears twice.
                var left = after is null ? first : first - DecisionMargin;
                rest = rest.Where(x => !(x.ExpiresAt > first && (x.Status == ApprovalStatus.Pending || (x.DecidedAt ?? x.FinishedAt) > left)));
            }

            if (after is { Pending: false })
                rest = rest.Where(x => EF.Functions.LessThan(ValueTuple.Create(x.CreatedAt, x.Id), ValueTuple.Create(after.Key, after.Id)));
            // Before Take: one decided between the two queries must not use up the slot that says there is more.
            var shown = items.Select(x => x.Request.Id).ToList();
            rest = rest.Where(x => !shown.Contains(x.Id));
            var page = await rest.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(query.Limit + 1 - items.Count).ToListAsync(ct);
            items.AddRange(page.Select(x => (x, false)));
        }

        if (items.Count <= query.Limit)
            return new ApprovalPage([.. items.Select(x => x.Request)], null);
        items.RemoveAt(query.Limit);
        var last = items[^1];
        var next = new ApprovalCursor(last.Pending, last.Pending ? last.Request.ExpiresAt : last.Request.CreatedAt, last.Request.Id,
            snapshot ?? DateTimeOffset.MinValue);
        return new ApprovalPage([.. items.Select(x => x.Request)], next.Encode());
    }

    public async Task<ApprovalCounts> CountInboxAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct)
    {
        var own = Requests.Where(x => x.OwnerUserId == ownerUserId);
        return new ApprovalCounts(
            await own.CountAsync(x => x.Status == ApprovalStatus.Pending && x.ExpiresAt > now, ct),
            await own.CountAsync(x => x.Status == ApprovalStatus.Rejected && x.DecidedBySuperadmin && x.OwnerAcknowledgedAt == null, ct));
    }

    public Task LockOwnerAsync(Guid ownerUserId, CancellationToken ct)
    {
        var key = $"approvals:owner:{ownerUserId:N}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    public async Task<IReadOnlyList<Guid>> ExpirePendingOfOwnerAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            UPDATE approvals.approval_requests SET "Status" = 'Expired', "FinishedAt" = {now}, "Version" = "Version" + 1
            WHERE "OwnerUserId" = {ownerUserId} AND "Status" = 'Pending' AND "ExpiresAt" <= {now}
            RETURNING "Id" AS "Value"
            """).ToListAsync(ct);

    public Task<DateTimeOffset?> FindNextExpiryAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct)
    {
        var pending = Requests.Where(x => x.Status == ApprovalStatus.Pending);
        if (credentialId is { } credential) pending = pending.Where(x => x.RequesterCredentialId == credential);
        if (ownerUserId is { } owner) pending = pending.Where(x => x.OwnerUserId == owner);
        return pending.MinAsync(x => (DateTimeOffset?)x.ExpiresAt, ct);
    }

    public Task<Guid?> FindRecentInterruptedAsync(Guid credentialId, string operation, string paramsHash, DateTimeOffset since,
        DateTimeOffset stuckBefore, CancellationToken ct) => Requests
        .Where(x => x.RequesterCredentialId == credentialId && x.Operation == operation && x.ParamsHash == paramsHash
                    && (x.Status == ApprovalStatus.Interrupted && x.FinishedAt >= since
                        || x.Status == ApprovalStatus.Executing && x.ExecutingSince >= since && x.ExecutingSince < stuckBefore))
        .OrderByDescending(x => x.FinishedAt ?? x.ExecutingSince)
        .Select(x => (Guid?)x.Id)
        .FirstOrDefaultAsync(ct);

    // The maintenance statements skip the rows that somebody else is changing: the next pass takes them.
    public async Task<IReadOnlyList<ApprovalRef>> ExpireDueAsync(DateTimeOffset now, int batch, CancellationToken ct) =>
        await db.Database.SqlQuery<ApprovalRef>($"""
            UPDATE approvals.approval_requests SET "Status" = 'Expired', "FinishedAt" = {now}, "Version" = "Version" + 1
            WHERE "Id" IN (
                SELECT "Id" FROM approvals.approval_requests WHERE "Status" = 'Pending' AND "ExpiresAt" <= {now}
                ORDER BY "ExpiresAt" LIMIT {batch} FOR UPDATE SKIP LOCKED)
            RETURNING "Id", "OwnerUserId"
            """).ToListAsync(ct);

    public async Task<IReadOnlyList<ApprovalRef>> MarkInterruptedOfOtherInstancesAsync(Guid instanceId, int batch, CancellationToken ct) =>
        await db.Database.SqlQuery<ApprovalRef>($"""
            UPDATE approvals.approval_requests SET "Status" = 'Interrupted', "FinishedAt" = {time.GetUtcNow()}, "Version" = "Version" + 1
            WHERE "Id" IN (
                SELECT "Id" FROM approvals.approval_requests
                WHERE "Status" = 'Executing' AND "ExecutingInstanceId" IS DISTINCT FROM {instanceId}
                ORDER BY "ExecutingSince" LIMIT {batch} FOR UPDATE SKIP LOCKED)
            RETURNING "Id", "OwnerUserId"
            """).ToListAsync(ct);

    public async Task<IReadOnlyList<ApprovalRef>> MarkStaleInterruptedAsync(DateTimeOffset executingBefore, int batch,
        CancellationToken ct) =>
        await db.Database.SqlQuery<ApprovalRef>($"""
            UPDATE approvals.approval_requests SET "Status" = 'Interrupted', "FinishedAt" = {time.GetUtcNow()}, "Version" = "Version" + 1
            WHERE "Id" IN (
                SELECT "Id" FROM approvals.approval_requests
                WHERE "Status" = 'Executing' AND "ExecutingSince" < {executingBefore}
                ORDER BY "ExecutingSince" LIMIT {batch} FOR UPDATE SKIP LOCKED)
            RETURNING "Id", "OwnerUserId"
            """).ToListAsync(ct);

    public async Task<IReadOnlyList<PendingRequester>> ListPendingRequestersAsync(Guid after, int batch, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<RequesterRow>($"""
            SELECT DISTINCT "RequesterCredentialId" AS "CredentialId", "RequesterKind" AS "Kind"
            FROM approvals.approval_requests WHERE "Status" = 'Pending' AND "RequesterCredentialId" > {after}
            ORDER BY "CredentialId" LIMIT {batch}
            """).ToListAsync(ct);
        return [.. rows.Select(x => new PendingRequester(Enum.Parse<RequesterKind>(x.Kind), x.CredentialId))];
    }

    private sealed record RequesterRow(Guid CredentialId, string Kind);

    public async Task<IReadOnlyList<ApprovalRef>> CancelPendingAsync(PendingSelector selector, string reason, DateTimeOffset now,
        int batch, CancellationToken ct)
    {
        if (selector is { CredentialId: null, OwnerUserId: null, ClientId: null })
            throw new ArgumentException("The selector selects everything.", nameof(selector));
        return await db.Database.SqlQuery<ApprovalRef>($"""
            UPDATE approvals.approval_requests
            SET "Status" = 'Cancelled', "FailureCode" = {reason}, "FinishedAt" = {now}, "Version" = "Version" + 1
            WHERE "Id" IN (
                SELECT "Id" FROM approvals.approval_requests
                WHERE "Status" = 'Pending' AND "ExpiresAt" > {now}
                  AND ({selector.CredentialId}::uuid IS NULL OR "RequesterCredentialId" = {selector.CredentialId}::uuid)
                  AND ({selector.OwnerUserId}::uuid IS NULL OR "OwnerUserId" = {selector.OwnerUserId}::uuid)
                  AND ({selector.ClientId}::text IS NULL OR "ClientId" = {selector.ClientId}::text)
                LIMIT {batch} FOR UPDATE SKIP LOCKED)
            RETURNING "Id", "OwnerUserId"
            """).ToListAsync(ct);
    }

    public Task<int> PurgeFinishedAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct) => db.Database.ExecuteSqlAsync($"""
        DELETE FROM approvals.approval_requests
        WHERE "Id" IN (
            SELECT "Id" FROM approvals.approval_requests
            WHERE "Status" NOT IN ('Pending', 'Executing') AND "FinishedAt" < {finishedBefore}
            LIMIT {batch} FOR UPDATE SKIP LOCKED)
        """, ct);
}

using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Spaces;

/// <summary>What a pass of <see cref="SpaceDeletion.ProcessAsync"/> did. <see cref="FailedSpaces"/> broke off: the next pass resumes them.</summary>
public sealed record SpaceDeletionResult(int SpacesCompleted, int NodesPurged, int VersionsPurged, long BytesFreed, int Batches, int FailedSpaces,
    string? Interruption = null, IReadOnlyList<Exception>? Errors = null);

/// <summary>
/// Delete a Space with all its content (issue 0068, storage.md 6.12). <see cref="DeleteAsync"/> only marks the Space <c>Deleting</c> (under the locks of 6.4, so no writer
/// is left inside it: N4 of 6.14) and answers <c>202</c>; <see cref="ProcessAsync"/> is the maintenance job that purges the Space in batches until nothing
/// is left, and then removes the Space, its root and its counter. Each batch is one transaction in the order of 6.4 (Nodes, Blobs in hash order, counters), and
/// it discounts only the Versions it really deleted (N5), so a purge or a retention that overlaps never discounts twice. The batches resume after a crash:
/// the state <c>Deleting</c> is the only thing they need.
/// </summary>
public sealed class SpaceDeletion(
    ISpaceRepository spaces,
    INodeRepository nodes,
    ISpaceContentPurger purger,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IBlobIndex blobs,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IStorageUnitOfWork unitOfWork,
    IIdentityQueries identity,
    StorageAdministrationGate gate,
    IAuditLog audit,
    IStorageEventPublisher events,
    IQuotaReservationRepository reservations,
    QuotaReservationReleaser releaser,
    TimeProvider time)
{

    private readonly VersionWriter _writer = new(nodes, spaces, versions, overrides, blobs, counters, userQuotas, unitOfWork, audit, events, time);

    /// <summary>How many Nodes each transaction deletes.</summary>
    public int BatchSize { get; init; } = 500;

    /// <summary>How many batches in a row may delete nothing (a retention or a trash purge took their rows) before the pass gives up with this Space.</summary>
    public const int MaxEmptyBatchesInARow = 5;

    // ---- DELETE /api/spaces/{id} ----

    /// <param name="principal">The caller.</param>
    /// <param name="spaceId">The Space to delete.</param>
    /// <param name="confirmName">The exact name of the Space (compared as it is written, not normalized).</param>
    /// <param name="sourceAddress">Address of the request, for the audit.</param>
    /// <param name="ct">Cancellation.</param>
    public Task DeleteAsync(CurrentPrincipal principal, Guid spaceId, string? confirmName, string? sourceAddress, CancellationToken ct) =>
        TranslateAsync(async () =>
        {
            await DeleteCoreAsync(principal, new SpaceId(spaceId), confirmName, sourceAddress, ct);
            return 0;
        });

    private async Task DeleteCoreAsync(CurrentPrincipal principal, SpaceId id, string? confirmName, string? sourceAddress, CancellationToken ct)
    {
        var space = await spaces.GetAsync(id, ct) ?? throw new StorageDomainException(SpaceErrorCodes.SpaceNotFound, "The Space does not exist.");
        // The policy first, so that whoever may not manage the Space learns nothing else about it; every denial is audited. A personal Space is
        // the business of the superadmin alone (Q67), even when its owner is assigned to the admin.
        var decision = gate.ForRole(principal);
        if (decision == ManagementDecision.Allowed)
            decision = await gate.ForSpaceAsync(principal, space.Id.Value, ct);
        if (decision == ManagementDecision.Allowed && space.Kind == SpaceKind.Personal && principal.Role != GlobalRole.Superadmin)
            decision = ManagementDecision.NotManageable;
        if (decision != ManagementDecision.Allowed)
        {
            var code = StorageAdministrationPolicy.ErrorCode(decision, forSpace: true);
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
                AuditOutcome.Denied, space.RootNodeId.Value, space.Id.Value, new Dictionary<string, string> { ["operation"] = "delete", ["error"] = code }, sourceAddress), ct);
            throw new StorageDomainException(code, "The principal cannot manage this Space.");
        }
        var owner = await identity.GetUserSummaryAsync(space.OwnerUserId.Value, ct)
                    ?? throw new StorageDomainException(SpaceErrorCodes.OwnerNotFound, "The owner does not exist.");
        if (space.State == SpaceState.Deleting)
            throw new StorageDomainException(SpaceErrorCodes.SpaceDeleting, "The Space is being deleted.");
        if (space.Kind == SpaceKind.Personal && owner.Status == IdentityUserStatus.Active)
            throw new StorageDomainException(SpaceErrorCodes.PersonalSpaceInUse, "The personal Space of an active user cannot be deleted.");
        if (!string.Equals(confirmName, space.Name.Value, StringComparison.Ordinal))
            throw new StorageDomainException(SpaceErrorCodes.ConfirmationMismatch, "confirmName must be the exact name of the Space.");

        var used = (await counters.GetAsync(UsageScope.ForSpace(id), ct)).UsedBytes;
        await unitOfWork.ExecuteAsync<int>(async token =>
        {
            // Levels 1 and 2 of 6.4: the lock of the Space (it also checks, under the lock, that the Space is not already being deleted), then its row.
            // FOR NO KEY UPDATE waits for every writer that holds the Space FOR SHARE and keeps out those that come later (N4 of 6.14).
            await nodes.LockTreeAsync(id, token);
            var locked = await spaces.GetForUpdateAsync(id, token) ?? throw new StorageDomainException(SpaceErrorCodes.SpaceNotFound, "The Space does not exist.");
            if (locked.OwnerUserId != space.OwnerUserId || locked.Kind != space.Kind)
                // Conditional write (issue 0081, authorization.md 7.6): the owner the caller was authorized against is no longer the owner, nothing is applied.
                throw new StorageDomainException(SpaceErrorCodes.SpaceOwnerChanged, "The Space changed owner while it was being deleted.");
            // The owner is read again under the lock (the check above may be old): a personal Space whose user was reactivated in between stays as it is.
            if (locked.Kind == SpaceKind.Personal
                && await identity.GetUserSummaryAsync(locked.OwnerUserId.Value, token) is not { Status: IdentityUserStatus.Deactivated })
                throw new StorageDomainException(SpaceErrorCodes.PersonalSpaceInUse, "The personal Space of an active user cannot be deleted.");
            locked.BeginDeletion(time.GetUtcNow());
            await spaces.UpdateAsync(locked, token);
            return 0;
        }, ct);

        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.SpaceDeleted, AuditOutcome.Succeeded,
            space.RootNodeId.Value, space.Id.Value, new Dictionary<string, string>
            {
                ["name"] = space.Name.Value,
                ["kind"] = space.Kind.ToString().ToLowerInvariant(),
                ["owner"] = space.OwnerUserId.Value.ToString(),
                ["usedBytes"] = Text(used),
            }, sourceAddress), ct);
    }

    // ---- maintenance: space-deletion ----

    private sealed class Progress
    {
        public int Nodes { get; set; }
        public int Versions { get; set; }
        public long Bytes { get; set; }
        public int Batches { get; set; }
        public bool Completed { get; set; }
    }

    private sealed record BatchOutcome(PurgeResult Result, bool Completed);

    /// <summary>
    /// One pass: every Space in <c>Deleting</c> is purged batch by batch until it is gone. A Space that breaks off does not stop the others; the next
    /// pass resumes it from where the committed batches left it.
    /// </summary>
    public async Task<SpaceDeletionResult> ProcessAsync(CancellationToken ct)
    {
        var total = new Progress();
        var completed = 0;
        var failed = 0;
        string? interruption = null;
        var errors = new List<Exception>();
        try
        {
            var pending = await spaces.ListAsync(new SpaceQuery(null, SpaceState.Deleting, null), ct);
            foreach (var space in pending)
            {
                ct.ThrowIfCancellationRequested();
                var progress = new Progress();
                try
                {
                    await PurgeSpaceAsync(space, progress, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    failed++;
                    errors.Add(e);
                    await AuditCompletionAsync(space, progress, AuditOutcome.Failed, "unexpected");
                }
                finally
                {
                    total.Nodes += progress.Nodes;
                    total.Versions += progress.Versions;
                    total.Bytes += progress.Bytes;
                    total.Batches += progress.Batches;
                }
                if (progress.Completed)
                    completed++;
            }
        }
        catch (Exception e)
        {
            // Cancelled between Spaces (or while listing): what was committed stays deleted and the next pass resumes.
            interruption = ct.IsCancellationRequested ? "cancelled" : "unexpected";
            if (e is not OperationCanceledException)
                errors.Add(e);
        }
        return new SpaceDeletionResult(completed, total.Nodes, total.Versions, total.Bytes, total.Batches, failed, interruption, errors.Count == 0 ? null : errors);
    }

    private async Task PurgeSpaceAsync(Space space, Progress progress, CancellationToken ct)
    {
        // The Space counter goes with the Space: its reservations are released first (and the users discounted), each in its own unit of work.
        var held = new List<QuotaReservation>();
        await foreach (var r in reservations.ListActiveBySpaceAsync(space.Id, ct))
            held.Add(r);
        foreach (var reservation in held)
            await releaser.ReleaseAsync(reservation, ReservationReleaseReason.SpaceDeleted, ct);
        var emptyInARow = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            BatchOutcome? outcome;
            try
            {
                outcome = await unitOfWork.ExecuteAsync(token => PurgeBatchAsync(space.Id, token), ct);
            }
            catch (OperationCanceledException)
            {
                await AuditCompletionAsync(space, progress, AuditOutcome.Failed, "cancelled");
                throw;
            }
            if (outcome is null)
                return; // somebody else finished it

            var result = outcome.Result;
            progress.Batches++;
            progress.Nodes += result.NodesDeleted;
            progress.Versions += result.Versions.Count;
            progress.Bytes += result.Versions.Sum(v => v.Size);
            // The batch is committed: its events go out whatever happens next.
            foreach (var v in result.Versions)
                await TryPublishAsync(new FileVersionPurged(v.Id.Value, v.NodeId.Value, space.Id.Value, v.BlobHash.Value, FilePurgeReason.SpaceDeleted,
                    v.AncestorIds ?? [], v.NodeName, v.WasCurrent));

            if (outcome.Completed)
            {
                progress.Completed = true;
                await TryPublishAsync(new SpaceDeleted(space.Id.Value));
                await AuditCompletionAsync(space, progress, AuditOutcome.Succeeded, null);
                return;
            }
            emptyInARow = result.NodesDeleted == 0 ? emptyInARow + 1 : 0;
            if (emptyInARow > MaxEmptyBatchesInARow)
                throw new StorageBusyException($"Deletion of Space {space.Id.Value}: {emptyInARow} batches in a row deleted nothing and the Space is not empty.");
        }
    }

    private async Task<BatchOutcome?> PurgeBatchAsync(SpaceId id, CancellationToken ct)
    {
        var current = await spaces.GetAsync(id, ct);
        if (current is null || current.State != SpaceState.Deleting)
            return null;

        // Levels 1 and 3 of 6.4 are taken by the repository (the lock of the Space and the Node rows of the batch, FOR UPDATE in Id order).
        var result = await purger.PurgeSpaceBatchAsync(id, current.RootNodeId, BatchSize, ct);
        if (result.Versions.Count > 0)
        {
            // Level 4: the Blobs in hash order, once for the batch; N5 of 6.14: only the Versions this batch deleted release a reference and bytes.
            await blobs.LockManyAsync(result.Versions.Select(v => v.BlobHash).Distinct().ToList(), ct);
            foreach (var version in result.Versions)
                await blobs.RemoveReferenceAsync(version.BlobHash, ct);
            // Level 5: the counter of the Space first, then the users in Id order. The warnings are not published: the Space is going away.
            var users = result.Versions.GroupBy(v => v.UploadedByUserId).OrderBy(g => g.Key.Value)
                .Select(g => new UserUsageDelta(g.Key, -g.Sum(v => v.Size))).ToList();
            await _writer.ApplyUsageAsync(id, new UsagePlan(-result.Versions.Sum(v => v.Size), users), 0, ct);
        }
        if (!result.RootGone)
            return new BatchOutcome(result, false);

        // Nothing is left below the root: the Space, its root and its counter go in the transaction of the last batch.
        await spaces.RemoveAsync(id, ct);
        return new BatchOutcome(result, true);
    }

    private Task AuditCompletionAsync(Space space, Progress progress, AuditOutcome outcome, string? interruption)
    {
        var details = new Dictionary<string, string>
        {
            ["name"] = space.Name.Value,
            ["nodeCount"] = Text(progress.Nodes),
            ["versionsPurged"] = Text(progress.Versions),
            ["bytesFreed"] = Text(progress.Bytes),
            ["batches"] = Text(progress.Batches),
        };
        if (interruption is not null)
            details["interruption"] = interruption;
        return audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.SpaceDeletionCompleted, outcome,
            space.RootNodeId.Value, space.Id.Value, details, null), CancellationToken.None);
    }

    private async Task TryPublishAsync(IStorageEvent @event)
    {
        try
        {
            await events.PublishAsync(@event, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Best effort, like the rest of the events published after a commit.
        }
    }

    private static async Task<T> TranslateAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (StorageDomainException e)
        {
            throw new SpaceException(e.Code, e.Message);
        }
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}

using System.Reflection;
using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Unit.Tests.Approvals;

internal sealed class FakeApprovalRepository : IApprovalRepository
{
    public List<ApprovalRequest> Items { get; } = [];

    /// <summary>Runs once, before the next conditional update: what another request does in between.</summary>
    public Action? BeforeTransition { get; set; }

    public List<(Guid Id, DateTimeOffset At)> Acknowledged { get; } = [];

    public Task AcknowledgeAsync(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        Acknowledged.Add((id, now));
        return Task.CompletedTask;
    }

    public List<ApprovalTransition> Transitions { get; } = [];

    /// <summary>How many of the next closings throw.</summary>
    public int FailingSaves { get; set; }

    // A copy, as the database gives: the change the domain makes on it is not stored until TryTransitionAsync.
    public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Items.SingleOrDefault(x => x.Id == id) is { } found
            ? (ApprovalRequest)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(found, null)!
            : null);

    public Task<ApprovalRequest?> FindPendingDuplicateAsync(Guid credentialId, string operation, string paramsHash, CancellationToken ct) =>
        Task.FromResult(Items.SingleOrDefault(x => x.RequesterCredentialId == credentialId && x.Operation == operation
                                                   && x.ParamsHash == paramsHash && x.Status == ApprovalStatus.Pending));

    public Task<int> CountPendingAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct) =>
        Task.FromResult(Pending(credentialId, ownerUserId).Count());

    public Task<int> CountPendingOfOperationAsync(Guid credentialId, string operation, CancellationToken ct) =>
        Task.FromResult(Pending(credentialId, null).Count(x => x.Operation == operation));

    public Task<int> CountUnsuccessfulOfOperationAsync(Guid credentialId, string operation, DateTimeOffset since, CancellationToken ct) =>
        Task.FromResult(Items.Count(x => x.Status is ApprovalStatus.Cancelled or ApprovalStatus.Rejected or ApprovalStatus.Expired or ApprovalStatus.Failed or ApprovalStatus.Interrupted
            && x.RequesterCredentialId == credentialId && x.Operation == operation && x.CreatedAt > since));

    public Task<bool> TryAddAsync(ApprovalRequest request, CancellationToken ct)
    {
        Items.Add(request);
        return Task.FromResult(true);
    }

    public Action? Locking { get; set; }
    public int SavesThatThrowAfterwards { get; set; }

    public Task LockOwnerAsync(Guid ownerUserId, CancellationToken ct)
    {
        Locking?.Invoke();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Guid>> ExpirePendingOfOwnerAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct)
    {
        var due = Pending(null, ownerUserId).Where(x => x.IsExpired(now)).ToList();
        foreach (var request in due)
            request.Expire(now);
        return Task.FromResult<IReadOnlyList<Guid>>([.. due.Select(x => x.Id)]);
    }

    public Task<DateTimeOffset?> FindNextExpiryAsync(Guid? credentialId, Guid? ownerUserId, CancellationToken ct) =>
        Task.FromResult(Pending(credentialId, ownerUserId).Min(x => (DateTimeOffset?)x.ExpiresAt));

    public Task<Guid?> FindRecentInterruptedAsync(Guid credentialId, string operation, string paramsHash, DateTimeOffset since,
        DateTimeOffset stuckBefore, CancellationToken ct) =>
        Task.FromResult(Items.Where(x => x.RequesterCredentialId == credentialId && x.Operation == operation && x.ParamsHash == paramsHash
                                         && (x.Status == ApprovalStatus.Interrupted && x.FinishedAt >= since
                                             || x.Status == ApprovalStatus.Executing && x.ExecutingSince >= since
                                                                                     && x.ExecutingSince < stuckBefore))
            .Select(x => (Guid?)x.Id).LastOrDefault());

    public Task<bool> TryTransitionAsync(Guid id, int expectedVersion, ApprovalTransition transition, CancellationToken ct)
    {
        var meanwhile = BeforeTransition;
        BeforeTransition = null;
        meanwhile?.Invoke();
        if (FailingSaves > 0 && transition.From == ApprovalStatus.Executing)
        {
            FailingSaves--;
            throw new InvalidOperationException("the database is away");
        }

        var stored = Items.Single(x => x.Id == id);
        // The closing is not conditioned by the version (issue 0274 may have moved the request meanwhile).
        var closing = transition.To is ApprovalStatus.Succeeded or ApprovalStatus.Failed;
        if ((!closing && stored.Version != expectedVersion) || stored.Status != transition.From) return Task.FromResult(false);
        Set(stored, nameof(ApprovalRequest.Status), transition.To);
        Set(stored, nameof(ApprovalRequest.Version), stored.Version + 1);
        if (transition.Reauthenticated) Set(stored, nameof(ApprovalRequest.Reauthenticated), true);
        if (closing)
        {
            typeof(ApprovalRequest).GetProperty(nameof(ApprovalRequest.ResultJson))!.SetValue(stored, transition.ResultJson);
            typeof(ApprovalRequest).GetProperty(nameof(ApprovalRequest.FailureCode))!.SetValue(stored, transition.FailureCode);
        }

        Transitions.Add(transition);
        if (SavesThatThrowAfterwards-- > 0) throw new TimeoutException("Saved, but the answer was lost.");
        return Task.FromResult(true);
    }

    public static void Set(ApprovalRequest request, string property, object value) =>
        typeof(ApprovalRequest).GetProperty(property)!.SetValue(request, value);

    public List<ApprovalQuery> Queries { get; } = [];

    // Newest first, as the real one; its cursor is the same type.
    public Task<ApprovalPage> ListAsync(ApprovalQuery query, CancellationToken ct)
    {
        Queries.Add(query);
        var items = Items.Where(x => query.OwnerUserId is null || x.OwnerUserId == query.OwnerUserId)
            .Where(x => query.Status is null || (query.AsOf is { } now && x.Status == ApprovalStatus.Pending && x.IsExpired(now)
                ? ApprovalStatus.Expired : x.Status) == query.Status)
            .Where(x => query.After is null || x.CreatedAt < query.After.Key)
            .OrderByDescending(x => x.CreatedAt).Take(query.Limit + 1).ToList();
        if (items.Count <= query.Limit) return Task.FromResult(new ApprovalPage(items, null));
        items.RemoveAt(query.Limit);
        return Task.FromResult(new ApprovalPage(items, new ApprovalCursor(false, items[^1].CreatedAt, items[^1].Id, query.AsOf ?? default).Encode()));
    }

    public Task<ApprovalCounts> CountInboxAsync(Guid ownerUserId, DateTimeOffset now, CancellationToken ct) =>
        Task.FromResult(new ApprovalCounts(
            Items.Count(x => x.OwnerUserId == ownerUserId && x.Status == ApprovalStatus.Pending && !x.IsExpired(now)),
            Items.Count(x => x.OwnerUserId == ownerUserId && x.Status == ApprovalStatus.Rejected && x.DecidedBySuperadmin
                             && x.OwnerAcknowledgedAt is null)));
    public Task<IReadOnlyList<ApprovalRef>> ExpireDueAsync(DateTimeOffset now, int batch, CancellationToken ct) =>
        Change(x => x.Status == ApprovalStatus.Pending && x.IsExpired(now), batch, x => x.Expire(now));

    public Task<IReadOnlyList<ApprovalRef>> MarkInterruptedOfOtherInstancesAsync(Guid instanceId, int batch, CancellationToken ct) =>
        Change(x => x.Status == ApprovalStatus.Executing && x.ExecutingInstanceId != instanceId, batch,
            x => x.Interrupt(x.ExecutingSince!.Value));

    public Task<IReadOnlyList<ApprovalRef>> MarkStaleInterruptedAsync(DateTimeOffset executingBefore, int batch,
        CancellationToken ct) =>
        Change(x => x.Status == ApprovalStatus.Executing && x.ExecutingSince < executingBefore,
            batch, x => x.Interrupt(executingBefore));

    public Task<IReadOnlyList<PendingRequester>> ListPendingRequestersAsync(Guid after, int batch, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PendingRequester>>([.. Items
            .Where(x => x.Status == ApprovalStatus.Pending && x.RequesterCredentialId.CompareTo(after) > 0)
            .Select(x => new PendingRequester(x.RequesterKind, x.RequesterCredentialId)).Distinct()
            .OrderBy(x => x.CredentialId).Take(batch)]);

    public Task<IReadOnlyList<ApprovalRef>> CancelPendingAsync(PendingSelector selector, string reason, DateTimeOffset now, int batch,
        CancellationToken ct) =>
        Change(x => x.Status == ApprovalStatus.Pending && !x.IsExpired(now)
                    && (selector.CredentialId is null || x.RequesterCredentialId == selector.CredentialId)
                    && (selector.OwnerUserId is null || x.OwnerUserId == selector.OwnerUserId)
                    && (selector.ClientId is null || x.ClientId == selector.ClientId), batch, x => x.Cancel(reason, now));

    public Task<int> PurgeFinishedAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct)
    {
        var purged = Items.Where(x => x.Status is not (ApprovalStatus.Pending or ApprovalStatus.Executing)
                                      && x.FinishedAt < finishedBefore).Take(batch).ToList();
        foreach (var request in purged)
            Items.Remove(request);
        return Task.FromResult(purged.Count);
    }

    private Task<IReadOnlyList<ApprovalRef>> Change(Func<ApprovalRequest, bool> which, int batch, Action<ApprovalRequest> change)
    {
        var changed = Items.Where(which).Take(batch).ToList();
        foreach (var request in changed)
            change(request);
        return Task.FromResult<IReadOnlyList<ApprovalRef>>([.. changed.Select(x => new ApprovalRef(x.Id, x.OwnerUserId))]);
    }

    private IEnumerable<ApprovalRequest> Pending(Guid? credentialId, Guid? ownerUserId) => Items.Where(x =>
        x.Status == ApprovalStatus.Pending && (credentialId is null || x.RequesterCredentialId == credentialId)
                                           && (ownerUserId is null || x.OwnerUserId == ownerUserId));
}

internal sealed class FakeUnitOfWork : IApprovalsUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
}

internal sealed class FakeEvents : IApprovalsEventPublisher
{
    public List<IApprovalsEvent> Published { get; } = [];

    public Exception? Failure { get; set; }

    public Task PublishAsync(IApprovalsEvent @event, CancellationToken ct)
    {
        if (Failure is not null) throw Failure;
        Published.Add(@event);
        return Task.CompletedTask;
    }
}

internal sealed class FakeAudit : IAuditLog
{
    public List<AuditRecord> Records { get; } = [];

    public Task RecordAsync(AuditRecord record, CancellationToken ct)
    {
        DeviceCloud.Audit.Application.AuditDetailsSanitizer.EnsureNoSecrets(record.Details);
        Records.Add(record);
        return Task.CompletedTask;
    }
}

internal sealed class FakeLabels(string? label = "Asistente") : IRequesterLabelSource
{
    public Task<string?> GetAsync(AiCredentialRef credential, CancellationToken ct) => Task.FromResult(label);
}

internal sealed class FakeApprovalsSettings : IApprovalsSettings
{
    public ApprovalsSettingsSnapshot Current { get; set; } = new();
}

internal sealed class FakeTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A clock whose timers only fire when the test says so: a timeout becomes an event, however loaded the machine is.</summary>
internal sealed class ManualTimers(DateTimeOffset now) : TimeProvider
{
    private readonly List<(TimerCallback Callback, object? State)> _timers = [];

    public override DateTimeOffset GetUtcNow() => now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_timers) _timers.Add((callback, state));
        return new Timer();
    }

    /// <summary>Lets every timer created so far run out.</summary>
    public void Elapse()
    {
        (TimerCallback Callback, object? State)[] due;
        lock (_timers) due = [.. _timers];
        foreach (var (callback, state) in due)
            callback(state);
    }

    private sealed class Timer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>The operation <c>test.noop</c> of the tests: it prepares without touching anything.</summary>
internal sealed class NoopOperation : IApprovalOperation
{
    public static readonly Guid Node = Guid.Parse("55555555-5555-5555-5555-555555555555");

    public string Operation { get; set; } = "test.noop";
    public bool RequiresReauthentication { get; set; }
    public int? MaxPendingPerCredential { get; set; }
    public string? TooManyPendingCode { get; set; }
    public Action? Describing { get; set; }
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;
    public string? RejectWith { get; set; }
    public List<CurrentPrincipal> PreparedBy { get; } = [];

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        PreparedBy.Add(requester);
        return Task.FromResult<ApprovalPreparation>(RejectWith is { } code
            ? new ApprovalPreparation.Rejected(code)
            : new ApprovalPreparation.Ok([Node], ApprovalFixtures.Json($$"""[{"id":"{{Node}}","version":1}]"""), "Operación de prueba",
                AiText.Of(("Motivo", "porque sí"))));
    }

    public string ViewHash { get; set; } = "view-1";
    public List<CurrentPrincipal> DescribedBy { get; } = [];

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        DescribedBy.Add(approver);
        Describing?.Invoke();
        return Task.FromResult(new ApprovalView(ApprovalFixtures.Json($$"""{"hash":"{{ViewHash}}"}"""), ViewHash));
    }

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => throw new NotSupportedException();

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        throw new NotSupportedException();
}

internal sealed class FakeVerifier : IReauthenticationVerifier
{
    public ReauthenticationCheck Answer { get; set; } = ReauthenticationCheck.Valid;
    public List<(Guid User, string Purpose, Guid Target, string Proof)> Consumed { get; } = [];

    public Task<ReauthenticationCheck> ConsumeAsync(CurrentPrincipal principal, string purpose, Guid targetId, string proof,
        CancellationToken ct)
    {
        Consumed.Add((principal.UserId, purpose, targetId, proof));
        return Task.FromResult(Answer);
    }
}

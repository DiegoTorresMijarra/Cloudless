using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Reauthentication;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Jobs.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0311: batched purge of the spent proofs of reauthentication (ADR-0017, application layer).</summary>
public class PurgeReauthenticationProofsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private sealed class InMemoryProofs : IReauthenticationProofRepository
    {
        public List<ReauthenticationProof> Items { get; } = [];
        public List<int> Batches { get; } = [];

        public Task<int> DeleteSpentAsync(DateTimeOffset before, int limit, CancellationToken ct)
        {
            var spent = Items.Where(p => p.ExpiresAt < before || p.ConsumedAt < before).Take(limit).ToList();
            spent.ForEach(p => Items.Remove(p));
            Batches.Add(spent.Count);
            return Task.FromResult(spent.Count);
        }

        public Task AddAsync(ReauthenticationProof proof, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryConsumeAsync(SecretHash hash, UserId userId, SessionId sessionId, string purpose, Guid targetId, DateTimeOffset now,
            CancellationToken ct) => throw new NotSupportedException();
        public Task<ReauthenticationProof?> FindAsync(SecretHash hash, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeLock : IIdentityMaintenanceLock, IAsyncDisposable
    {
        public bool Held { get; set; }

        public Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken ct)
        {
            if (Held) return Task.FromResult<IAsyncDisposable?>(null);
            Held = true;
            return Task.FromResult<IAsyncDisposable?>(this);
        }

        public ValueTask DisposeAsync()
        {
            Held = false;
            return ValueTask.CompletedTask;
        }
    }

    private readonly InMemoryProofs _proofs = new();
    private readonly FakeLock _lock = new();
    private readonly FakeTimeProvider _clock = new(Now);

    private PurgeReauthenticationProofs Sut() => new(_proofs, _lock, _clock);

    /// <summary>A proof whose last relevant instant (consumption or expiry) was <paramref name="ago"/> before now.</summary>
    private ReauthenticationProof Add(TimeSpan ago, bool consumed)
    {
        var user = UserId.New();
        var session = SessionId.New();
        var target = Guid.NewGuid();
        var lifetime = TimeSpan.FromMinutes(5);
        var at = Now - ago;
        var created = consumed ? at - TimeSpan.FromMinutes(1) : at - lifetime;
        var proof = ReauthenticationProof.Issue(user, session, "approval", target, SecretHash.FromBytes(new byte[32]), created, lifetime);
        if (consumed)
            Assert.Null(proof.Consume(user, session, "approval", target, at));
        _proofs.Items.Add(proof);
        return proof;
    }

    [Fact]
    public async Task Only_the_proofs_spent_more_than_24_hours_ago_are_deleted_and_a_second_pass_deletes_nothing()
    {
        Add(TimeSpan.FromHours(25), consumed: true);
        Add(TimeSpan.FromHours(25), consumed: false);
        var recentConsumed = Add(TimeSpan.FromHours(1), consumed: true);
        var recentExpired = Add(TimeSpan.FromHours(1), consumed: false);

        Assert.Equal(2, await Sut().RunAsync(CancellationToken.None));
        Assert.Equal([recentConsumed, recentExpired], _proofs.Items);
        Assert.Equal(0, await Sut().RunAsync(CancellationToken.None));
        Assert.False(_lock.Held);
    }

    [Fact]
    public async Task The_deletion_goes_in_batches_until_one_is_not_full()
    {
        for (var i = 0; i < 2 * PurgeReauthenticationProofs.BatchSize + 7; i++)
            Add(TimeSpan.FromHours(30), consumed: false);

        Assert.Equal(2 * PurgeReauthenticationProofs.BatchSize + 7, await Sut().RunAsync(CancellationToken.None));
        Assert.Equal([PurgeReauthenticationProofs.BatchSize, PurgeReauthenticationProofs.BatchSize, 7], _proofs.Batches);
    }

    [Fact]
    public async Task With_another_pass_running_nothing_is_done()
    {
        Add(TimeSpan.FromHours(30), consumed: false);
        _lock.Held = true;

        Assert.Null(await Sut().RunAsync(CancellationToken.None));
        Assert.Empty(_proofs.Batches);
    }

    private sealed class JobSut(IServiceScopeFactory scopes, FakeTimeProvider time, CancellationTokenSource stop, int passes)
        : PurgeReauthenticationProofsJobService(scopes, time, NullLogger<PurgeReauthenticationProofsJobService>.Instance)
    {
        public List<TimeSpan> Waits { get; } = [];

        protected override Task WaitAsync(TimeSpan delay, CancellationToken ct)
        {
            Waits.Add(delay);
            if (Waits.Count > passes)
                stop.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task RunAsync(CancellationToken ct) => ExecuteAsync(ct);
    }

    [Fact]
    public async Task The_job_waits_the_startup_delay_then_purges_once_a_day()
    {
        Add(TimeSpan.FromHours(30), consumed: false);
        var services = new ServiceCollection();
        services.AddScoped(_ => Sut());
        using var provider = services.BuildServiceProvider();
        using var stop = new CancellationTokenSource();
        var job = new JobSut(provider.GetRequiredService<IServiceScopeFactory>(), _clock, stop, passes: 2);

        await job.RunAsync(stop.Token);

        Assert.Equal([PurgeReauthenticationProofsJobService.StartupDelay, TimeSpan.FromDays(1), TimeSpan.FromDays(1)], job.Waits);
        Assert.Empty(_proofs.Items);
    }

    [Fact]
    public async Task A_failed_pass_returns_null_and_does_not_throw()
    {
        var services = new ServiceCollection();
        services.AddScoped<PurgeReauthenticationProofs>(_ => throw new InvalidOperationException("boom"));
        using var provider = services.BuildServiceProvider();
        using var stop = new CancellationTokenSource();
        var job = new JobSut(provider.GetRequiredService<IServiceScopeFactory>(), _clock, stop, passes: 1);

        Assert.Null(await job.RunOnceAsync(CancellationToken.None));
    }
}

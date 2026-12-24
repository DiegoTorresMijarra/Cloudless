using System.Net;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Poller, queue and scheduler on a real state store, with a scripted server.</summary>
public sealed class SchedulerTests : IAsyncLifetime
{
    private readonly StateFolder _folder = new();
    private readonly Clock _clock = new();
    private readonly Server _server;
    private readonly Conditions _conditions = new();
    private readonly Launcher _launcher;
    private readonly JobRunGate _gate = new();
    private IAgentStateStore _store = null!;
    private JobScheduler _scheduler = null!;

    public SchedulerTests()
    {
        _server = new Server(_clock);
        _launcher = new Launcher(_clock);
    }

    public async Task InitializeAsync()
    {
        _store = await _folder.OpenAsync();
        _launcher.Store = _store;
        _scheduler = new JobScheduler(new JobsPoller(_server, _store, _clock), _store, _conditions, _launcher, _gate, _clock);
    }

    public async Task DisposeAsync()
    {
        await _store.DisposeAsync();
        _folder.Dispose();
    }

    private async Task<int> TickAfter(TimeSpan time)
    {
        _clock.Now += time;
        var before = _launcher.Launched.Count;
        await _scheduler.TickAsync();
        return _launcher.Launched.Count - before;
    }

    [Fact]
    public async Task Without_network_the_last_copy_is_followed_and_the_query_retried_with_its_ETag()
    {
        _server.Add("Fotos", interval: 60);
        await TickAfter(TimeSpan.Zero);
        _server.Offline = true;
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(61)));
        Assert.Single(await _store.GetJobCopiesAsync());

        _server.Offline = false;
        await TickAfter(TimeSpan.FromMinutes(6));
        Assert.Equal(_server.ETag, _server.LastIfNoneMatch);
    }

    [Fact]
    public async Task Jobs_run_one_per_pass_oldest_first_and_never_twice_at_once()
    {
        var first = _server.Add("B", interval: 30);
        var second = _server.Add("A", interval: 60);
        await TickAfter(TimeSpan.Zero);
        Assert.Equal(1, await TickAfter(TimeSpan.FromHours(2)));
        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
        Assert.Equal([first, second], _launcher.Launched.Select(d => d.Job.Id));

        using var held = _gate.TryEnter(first);
        Assert.Equal(1, await TickAfter(TimeSpan.FromHours(2)));
        Assert.Equal(second, _launcher.Launched[^1].Job.Id);
        Assert.Equal(0, await TickAfter(TimeSpan.Zero));
    }

    [Fact]
    public async Task An_unfinished_Run_blocks_another_of_its_Job()
    {
        var job = _server.Add("Fotos", interval: 60);
        await TickAfter(TimeSpan.Zero);
        await _store.SaveRunAsync(StateFolder.Run(Guid.NewGuid()) with { JobId = job, StartedAt = _clock.Now, FinishedAt = null, EndReason = null });
        Assert.Equal(0, await TickAfter(TimeSpan.FromHours(3)));
    }

    [Fact]
    public async Task Run_requested_skips_conditions_and_is_not_executed_twice()
    {
        _server.Add("Fotos", interval: 600, wifiOnly: true, runRequested: true);
        _conditions.Network = ConditionState.NotMet;
        _launcher.Server = _server;
        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
        Assert.Equal(RunTrigger.Manual, _launcher.Launched[0].Trigger);
        _server.Offline = true;
        Assert.Equal(0, await TickAfter(TimeSpan.FromMinutes(6)));
    }

    [Fact]
    public async Task A_second_request_after_the_first_is_executed_even_if_the_answer_looks_the_same()
    {
        _server.Add("Fotos", interval: 600, runRequested: true);
        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
        // The launcher left the mark set on the server: the button was pressed again while it ran.
        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
    }

    [Theory]
    [InlineData(ConditionState.Unknown, 1)]
    [InlineData(ConditionState.NotMet, 0)]
    public async Task Conditions_hold_a_scheduled_Run_and_an_unknown_one_is_met(ConditionState state, int runs)
    {
        _server.Add("Fotos", interval: 60, wifiOnly: true);
        _conditions.Network = state;
        await TickAfter(TimeSpan.Zero);
        Assert.Equal(runs, await TickAfter(TimeSpan.FromMinutes(61)));
        _conditions.Network = ConditionState.Met;
        Assert.Equal(1 - runs, await TickAfter(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_deferred_Run_waits_for_Retry_After()
    {
        _server.Add("Fotos", interval: 60);
        await TickAfter(TimeSpan.Zero);
        _launcher.Next = new RunOutcome(RunOutcomeKind.Deferred, TimeSpan.FromHours(1));
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(61)));
        Assert.Equal(0, await TickAfter(TimeSpan.FromMinutes(30)));
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(31)));
    }

    [Fact]
    public async Task A_clock_set_back_does_not_stop_the_pauta_nor_cause_a_burst()
    {
        _server.Add("Fotos", interval: 60);
        await TickAfter(TimeSpan.Zero);
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(61)));
        Assert.Equal(0, await TickAfter(TimeSpan.FromDays(-30)));
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(61)));
        Assert.Equal(0, await TickAfter(TimeSpan.FromMinutes(1)));
        Assert.Equal(1, await TickAfter(TimeSpan.FromDays(60)));
        Assert.Equal(0, await TickAfter(TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task A_skewed_clock_leaves_a_note_and_the_bandwidth_limit_is_kept()
    {
        _server.Skew = TimeSpan.FromHours(2);
        _server.BandwidthLimit = 1000;
        _server.Add("Fotos", interval: 60);
        Assert.Equal(0, await TickAfter(TimeSpan.Zero));
        Assert.Equal(StatusSeverity.Warning, Assert.Single(await _store.GetStatusNotesAsync()).Severity);
        Assert.Equal("1000", await _store.GetConfigAsync(AgentConfigKeys.UploadBandwidthLimitBytesPerSecond));
    }

    [Fact]
    public async Task An_invalid_session_stops_the_queries_and_asks_to_link_again()
    {
        _server.Add("Fotos", interval: 60);
        _server.Error = new ProtocolException(HttpStatusCode.BadRequest, "invalid_grant", false, null, null);
        await TickAfter(TimeSpan.Zero);
        await TickAfter(TimeSpan.FromHours(1));
        Assert.Equal(1, _server.Queries);
        Assert.Equal(PollResult.RelinkRequired, _scheduler.StoppedBy);
        Assert.Equal("RelinkRequired", await _store.GetConfigAsync(AgentConfigKeys.CredentialState));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 3, 10, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Conditions : IDeviceConditions
    {
        public ConditionState Network { get; set; } = ConditionState.Met;

        public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken cancellationToken = default) => Task.FromResult(Network);

        public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken cancellationToken = default) => Task.FromResult(ConditionState.Met);
    }

    private sealed class Launcher(Clock clock) : IRunLauncher
    {
        public List<DueRun> Launched { get; } = [];
        public IAgentStateStore Store { get; set; } = null!;
        public Server? Server { get; set; }
        public RunOutcome? Next { get; set; }

        public async Task<RunOutcome> RunAsync(DueRun due, CancellationToken cancellationToken)
        {
            Launched.Add(due);
            var outcome = Next ?? new RunOutcome(RunOutcomeKind.Completed);
            Next = null;
            if (outcome.Kind == RunOutcomeKind.Completed)
            {
                await Store.SaveRunAsync(StateFolder.Run(Guid.NewGuid(), LocalRunPhase.Done) with { JobId = due.Job.Id, StartedAt = clock.Now, FinishedAt = clock.Now }, cancellationToken);
                Server?.ClearRunRequested();
            }

            return outcome;
        }
    }

    private sealed class Server(Clock clock) : IBackupProtocolClient
    {
        private readonly List<AgentJob> _jobs = [];

        public bool Offline { get; set; }
        public Exception? Error { get; set; }
        public TimeSpan Skew { get; set; }
        public long? BandwidthLimit { get; set; }
        public int Queries { get; private set; }
        public string? LastIfNoneMatch { get; private set; }
        public string ETag => $"\"{JsonSerializer.Serialize(_jobs).GetHashCode()}-{BandwidthLimit}\"";

        public Guid Add(string name, int interval, bool wifiOnly = false, bool runRequested = false)
        {
            var job = new AgentJob(Guid.NewGuid(), name, 1, true, Guid.NewGuid(), default,
                new AgentSchedule(ScheduleKind.Interval, interval, null, "Europe/Madrid", wifiOnly, false),
                [new AgentJobSource(name, "/home/lucia/" + name, null)], null, runRequested);
            _jobs.Add(job);
            return job.Id;
        }

        public void ClearRunRequested()
        {
            for (var i = 0; i < _jobs.Count; i++)
                _jobs[i] = _jobs[i] with { RunRequested = false };
        }

        public Task<ConditionalResult<DeviceJobsResponse>> GetJobsAsync(string? etag, CancellationToken ct)
        {
            Queries++;
            LastIfNoneMatch = etag;
            if (Offline)
                throw new HttpRequestException("offline");
            if (Error is not null)
                throw Error;
            return Task.FromResult(etag == ETag
                ? new ConditionalResult<DeviceJobsResponse>(true, null, etag)
                : new ConditionalResult<DeviceJobsResponse>(false,
                    new DeviceJobsResponse(Guid.NewGuid(), clock.Now + Skew, [.. _jobs], new AgentDeviceSettings(BandwidthLimit)), ETag));
        }

        public Task<ProtocolInfo> GetProtocolAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<RunDto> OpenRunAsync(OpenRunRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<RunDto> GetRunAsync(Guid runId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ManifestBatchResponse> SubmitBatchAsync(Guid runId, ManifestBatchRequest batch, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClosePlanOutcome> ClosePlanAsync(Guid runId, ClosePlanRequest request, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<PendingUploadDto> ListPendingUploadsAsync(Guid runId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReplanResponse> ReplanAsync(Guid runId, ReplanRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<RunReport> CompleteAsync(Guid runId, CompleteRunRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task CancelAsync(Guid runId, CancelRunRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<UploadStatusDto> GetUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UploadStatusDto> FinalizeUploadAsync(string uploadId, CancellationToken ct) => throw new NotSupportedException();
    }
}

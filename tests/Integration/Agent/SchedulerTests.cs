using System.Net;
using System.Runtime.Versioning;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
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
    public async Task An_unfinished_Run_is_resumed_instead_of_opening_another()
    {
        var job = _server.Add("Fotos", interval: 60);
        await TickAfter(TimeSpan.Zero);
        var run = StateFolder.Run(Guid.NewGuid()) with { JobId = job, StartedAt = _clock.Now, FinishedAt = null, EndReason = null };
        await _store.SaveRunAsync(run);

        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
        Assert.Equal((run.Id, run.Trigger, run.StartedAt), (_launcher.Launched[0].Resume?.Id, _launcher.Launched[0].Trigger, _launcher.Launched[0].DueAt));
        Assert.Equal(0, await TickAfter(TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task A_cut_in_the_middle_is_resumed_after_the_next_query()
    {
        _server.Add("Fotos", interval: 60);
        await TickAfter(TimeSpan.Zero);
        _launcher.Cuts = 1;
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(61)));
        Assert.Equal(0, await TickAfter(TimeSpan.FromSeconds(30)));

        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(5)));
        Assert.NotNull(_launcher.Launched[1].Resume);
        Assert.Empty(await _store.GetUnfinishedRunsAsync());
        Assert.Equal(0, await TickAfter(TimeSpan.FromMinutes(6)));
    }

    [Fact]
    public async Task A_Job_that_keeps_failing_neither_spins_nor_takes_the_turn_of_another()
    {
        var failing = _server.Add("A", interval: 30);
        var other = _server.Add("B", interval: 60);
        await TickAfter(TimeSpan.Zero);
        _launcher.Cuts = int.MaxValue;
        _launcher.CutOnly = failing;
        // Each attempt lasts longer than the time between queries.
        _launcher.CutLasts = TimeSpan.FromMinutes(10);

        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(61)));
        Assert.Equal(1, await TickAfter(TimeSpan.FromSeconds(30)));
        Assert.Equal(other, _launcher.Launched[^1].Job.Id);
        Assert.Equal(1, await TickAfter(TimeSpan.FromSeconds(30)));
        Assert.Equal(failing, _launcher.Launched[^1].Job.Id);

        _launcher.CutLasts = TimeSpan.Zero;
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(6)));
        Assert.Equal(0, await TickAfter(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, await TickAfter(TimeSpan.FromSeconds(30)));
    }

    [Theory]
    [InlineData(RunTrigger.Scheduled, 0)]
    [InlineData(RunTrigger.Manual, 1)]
    public async Task A_resumption_keeps_the_conditions_of_its_trigger(RunTrigger trigger, int runs)
    {
        var job = _server.Add("Fotos", interval: 600, wifiOnly: true);
        await TickAfter(TimeSpan.Zero);
        await _store.SaveRunAsync(StateFolder.Run(Guid.NewGuid()) with { JobId = job, Trigger = trigger, StartedAt = _clock.Now });
        _conditions.Network = ConditionState.NotMet;
        Assert.Equal(runs, await TickAfter(TimeSpan.Zero));
        _conditions.Network = ConditionState.Met;
        Assert.Equal(1 - runs, await TickAfter(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_disabled_Job_is_not_resumed_until_it_is_enabled_again()
    {
        var job = _server.Add("Fotos", interval: 60);
        _server.Change(job, j => j with { Enabled = false });
        await TickAfter(TimeSpan.Zero);
        await _store.SaveRunAsync(StateFolder.Run(Guid.NewGuid()) with { JobId = job, StartedAt = _clock.Now });
        Assert.Equal(0, await TickAfter(TimeSpan.FromHours(2)));

        _server.Change(job, j => j with { Enabled = true });
        Assert.Equal(1, await TickAfter(TimeSpan.FromMinutes(6)));
        Assert.NotNull(_launcher.Launched[0].Resume);
    }

    [Fact]
    public async Task A_request_made_with_a_Run_halfway_waits_for_its_own_Run()
    {
        var job = _server.Add("Fotos", interval: 600, runRequested: true);
        await _store.SaveRunAsync(StateFolder.Run(Guid.NewGuid()) with { JobId = job, Trigger = RunTrigger.Scheduled, StartedAt = _clock.Now });

        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
        Assert.NotNull(_launcher.Launched[0].Resume);
        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
        Assert.Equal((RunTrigger.Manual, null), (_launcher.Launched[1].Trigger, _launcher.Launched[1].Resume));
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
    public async Task Each_list_of_jobs_received_prunes_the_state_and_a_failed_query_does_not()
    {
        var job = _server.Add("Fotos", interval: 60);
        var poller = new JobsPoller(_server, _store, _clock);
        var run = Guid.NewGuid();
        async Task<int> EntriesAfter(PollResult expected)
        {
            await _store.SaveRunAsync(StateFolder.Run(run, LocalRunPhase.Done) with { JobId = job });
            await _store.SaveRunEntriesAsync([StateFolder.RunEntry(run, 1, "a")]);
            Assert.Equal(expected, await poller.PollAsync());
            return (await _store.GetRunEntriesAsync(run)).Count;
        }

        _server.Offline = true;
        Assert.Equal(1, await EntriesAfter(PollResult.Unavailable));
        _server.Offline = false;
        Assert.Equal(0, await EntriesAfter(PollResult.Updated));
        Assert.Equal(0, await EntriesAfter(PollResult.NotModified));
    }

    [Fact]
    public async Task A_second_request_after_the_first_is_executed_even_if_the_answer_looks_the_same()
    {
        _server.Add("Fotos", interval: 600, runRequested: true);
        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
        // The launcher left the mark set on the server: the button was pressed again while it ran.
        Assert.Equal(1, await TickAfter(TimeSpan.Zero));
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task A_network_that_nmcli_reports_as_metered_opens_no_Run_of_a_wifiOnly_Job()
    {
        using var nmcli = new FakeNmcli("GENERAL.METERED:yes\nIP4.GATEWAY:192.168.1.1\n");
        var scheduler = new JobScheduler(
            new JobsPoller(_server, _store, _clock), _store, new LinuxDeviceConditions(nmcli.Options), _launcher, _gate, _clock);
        _server.Add("Fotos", interval: 60, wifiOnly: true);
        await scheduler.TickAsync();
        _clock.Now += TimeSpan.FromMinutes(61);

        Assert.False(await scheduler.TickAsync());
        Assert.Empty(_launcher.Launched);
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

    [Theory]
    [InlineData("json")]
    [InlineData("data")]
    [InlineData("invalid")]
    [InlineData("empty")]
    public async Task An_answer_that_cannot_be_understood_leaves_the_last_copy(string kind)
    {
        _server.Add("Fotos", interval: 60);
        await TickAfter(TimeSpan.Zero);
        _server.Error = kind switch
        {
            "json" => new JsonException("'<' is an invalid start of a value"),
            "data" => new InvalidDataException("empty body"),
            "invalid" => new InvalidOperationException("unknown charset"),
            _ => null,
        };
        _server.NoJobsList = kind == "empty";

        var result = await Record(() => new JobsPoller(_server, _store, _clock).PollAsync());

        Assert.Equal((null, PollResult.Unavailable), result);
        Assert.Single(await _store.GetJobCopiesAsync());
    }

    private static async Task<(string?, PollResult?)> Record(Func<Task<PollResult>> poll)
    {
        try
        {
            return (null, await poll());
        }
        catch (Exception e)
        {
            return (e.GetType().Name, null);
        }
    }

    [Fact]
    public async Task A_pass_that_fails_is_logged_without_secrets_and_retried_with_backoff_until_the_loop_is_stopped()
    {
        using var stop = new CancellationTokenSource();
        var time = new LoopTime();
        var log = new List<string>();
        var scheduler = new JobScheduler(
            new JobsPoller(_server, _store, time), _store, _conditions, _launcher, _gate, time, log: log.Add);
        _server.Error = new ArgumentException("refresh_token=s3cr3t");
        time.OnDelay = waits =>
        {
            if (waits == 6)
                _server.Error = null;
            if (waits == 7)
                stop.Cancel();
        };

        var ended = await Assert.ThrowsAnyAsync<Exception>(() => scheduler.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.IsAssignableFrom<OperationCanceledException>(ended);
        Assert.Equal([30, 60, 120, 240, 300, 300, 30], time.Waits.Select(w => (int)w.TotalSeconds));
        Assert.Equal(6, log.Count(l => l.Contains(nameof(ArgumentException))));
        Assert.DoesNotContain(log, l => l.Contains("s3cr3t"));
        Assert.Null(scheduler.StoppedBy);
    }

    // Every wait of the loop ends at once, and the clock moves by it.
    private sealed class LoopTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 3, 10, 10, 0, 0, TimeSpan.Zero);

        public List<TimeSpan> Waits { get; } = [];
        public Action<int> OnDelay { get; set; } = _ => { };

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Add(dueTime);
            _now += dueTime;
            OnDelay(Waits.Count);
            return System.CreateTimer(callback, state, TimeSpan.FromMilliseconds(1), period);
        }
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
        public int Cuts { get; set; }
        public Guid? CutOnly { get; set; }
        public TimeSpan CutLasts { get; set; }

        public async Task<RunOutcome> RunAsync(DueRun due, CancellationToken cancellationToken)
        {
            Launched.Add(due);
            var outcome = Next ?? new RunOutcome(RunOutcomeKind.Completed);
            Next = null;
            var run = due.Resume ?? StateFolder.Run(Guid.NewGuid()) with { JobId = due.Job.Id, Trigger = due.Trigger, StartedAt = clock.Now };
            if (Cuts > 0 && (CutOnly ?? due.Job.Id) == due.Job.Id)
            {
                // The network goes halfway: the local Run stays open.
                Cuts--;
                await Store.SaveRunAsync(run, cancellationToken);
                clock.Now += CutLasts;
                throw new HttpRequestException("cut");
            }

            if (outcome.Kind == RunOutcomeKind.Completed)
            {
                await Store.SaveRunAsync(run with { Phase = LocalRunPhase.Done, FinishedAt = clock.Now }, cancellationToken);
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
        public bool NoJobsList { get; set; }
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

        public void Change(Guid jobId, Func<AgentJob, AgentJob> change)
        {
            var i = _jobs.FindIndex(j => j.Id == jobId);
            _jobs[i] = change(_jobs[i]);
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
            if (NoJobsList)
            {
                // A 200 with `{}`: every field is missing.
                return Task.FromResult(new ConditionalResult<DeviceJobsResponse>(
                    false, JsonSerializer.Deserialize<DeviceJobsResponse>("{}", ProtocolJson.Options), "\"other\""));
            }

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

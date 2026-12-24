using System.Net;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Core.Updates;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Unit.Tests.Client;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0206: notice of a new version and of a protocol the server does not take.</summary>
public sealed class AgentUpdateTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);
    private readonly RestoreStateFake _state = new();
    private readonly ManualTimeProvider _time = new();
    private readonly Catalog _catalog = new();
    private readonly List<string> _log = [];

    private sealed class Catalog : IAgentReleaseClient
    {
        private int _calls;
        public volatile string? Version = "1.5.0";
        public volatile AgentReleaseProtocolDto? Protocol = new(1, 1);
        public volatile Exception? Failure;
        public volatile string Os = "linux";

        public int Calls => Volatile.Read(ref _calls);

        public Task<AgentReleaseCatalog> GetCatalogAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Failure is { } failure
                ? Task.FromException<AgentReleaseCatalog>(failure)
                : Task.FromResult(new AgentReleaseCatalog(
                    Version, null, Protocol, [new("devicecloud-agent-pc", Os, "x64", "deb", "p.deb", 1, "sha256:00", "", "")], null));
        }
    }

    private UpdateWatch Watch(string current = "1.4.2") => new(_state, _time, current, "linux", "x64", Day, line =>
    {
        lock (_log)
            _log.Add(line);
    });

    private int Notices()
    {
        lock (_log)
            return _log.Count(l => l.Contains("Hay una versión nueva", StringComparison.Ordinal));
    }

    private StatusNote? Note(string key) => _state.Notes.GetValueOrDefault(key);

    // The clock is virtual; what waits on it runs on the pool.
    private async Task UntilAsync(Func<bool> condition, TimeSpan step = default)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            _time.Advance(step);
            await Task.Delay(5);
        }
        Assert.True(condition());
    }

    private static Task<bool> Linked(CancellationToken ct) => Task.FromResult(true);

    [Theory]
    [InlineData("1.5.0", "1.4.2", true)]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.5.0", "1.5.0-rc.1", true)]
    [InlineData("1.4.2", "1.4.2", false)]
    [InlineData("1.4.1", "1.4.2", false)]
    [InlineData("1.5.0-rc.1", "1.5.0", false)]
    [InlineData("1.4.2+build.9", "1.4.2", false)]
    [InlineData("1.5", "1.4.2", false)]
    [InlineData("v1.5.0", "1.4.2", false)]
    [InlineData("1.5.0\nERROR forged", "1.4.2", false)]
    [InlineData("1.5.0-\u001b[2J", "1.4.2", false)]
    [InlineData(null, "1.4.2", false)]
    public void Versions_are_compared_as_semver(string? candidate, string current, bool newer) =>
        Assert.Equal(newer, ReleaseVersion.IsNewer(candidate, current));

    [Fact]
    public void A_version_of_thousands_of_characters_is_ignored() =>
        Assert.False(ReleaseVersion.IsNewer($"2.0.0-{new string('a', 5000)}", "1.0.0"));

    [Fact]
    public async Task A_newer_version_is_noted_and_logged_once_a_day_across_restarts()
    {
        await Watch().CheckAsync(_catalog, Ct);
        _time.Advance(TimeSpan.FromHours(2));
        await Watch().CheckAsync(_catalog, Ct);

        Assert.Contains("\"1.5.0\"", Note(UpdateWatch.NoteKey)?.Json ?? "", StringComparison.Ordinal);
        Assert.Equal(1, Notices());
        Assert.Contains("(1.5.0)", _log[0], StringComparison.Ordinal);

        _time.Advance(Day);
        await Watch().CheckAsync(_catalog, Ct);

        Assert.Equal(2, Notices());
    }

    [Theory]
    [InlineData("1.4.2")]
    [InlineData(null)]
    [InlineData("1.5.0\r\nforged")]
    public async Task Nothing_is_said_without_a_newer_version(string? version)
    {
        await _state.SaveStatusNoteAsync(new StatusNote(UpdateWatch.NoteKey, StatusSeverity.Info, "{}", _time.GetUtcNow()), Ct);
        _catalog.Version = version;

        await Watch().CheckAsync(_catalog, Ct);

        Assert.Equal(1, _catalog.Calls);
        Assert.Null(Note(UpdateWatch.NoteKey));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task A_version_without_a_package_for_this_platform_is_not_announced()
    {
        _catalog.Os = "windows";

        await Watch().CheckAsync(_catalog, Ct);

        Assert.Null(Note(UpdateWatch.NoteKey));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task A_catalogue_that_fails_keeps_what_was_known_and_does_not_throw()
    {
        await Watch().CheckAsync(_catalog, Ct);
        var known = Note(UpdateWatch.NoteKey);
        _catalog.Failure = new HttpRequestException("secret-body");

        await Watch().CheckAsync(_catalog, Ct);

        Assert.Equal(2, _catalog.Calls);
        Assert.NotNull(known);
        Assert.Equal(known, Note(UpdateWatch.NoteKey));
        Assert.DoesNotContain(_log, l => l.Contains("secret-body", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_note_left_by_an_older_agent_goes_away_without_the_server()
    {
        await Watch().CheckAsync(_catalog, Ct);
        _catalog.Failure = new HttpRequestException("unreachable");
        using var over = new CancellationTokenSource();

        var running = Watch(current: "1.5.0").WatchAsync(_catalog, over.Token);
        await UntilAsync(() => _catalog.Calls == 2);
        await over.CancelAsync();
        await running;

        Assert.Null(Note(UpdateWatch.NoteKey));
    }

    [Fact]
    public async Task The_catalogue_is_asked_at_the_start_and_then_once_an_interval()
    {
        var watch = Watch();
        using var over = new CancellationTokenSource();
        var running = watch.WatchAsync(_catalog, over.Token);
        await UntilAsync(() => _catalog.Calls == 1);

        _time.Advance(Day - TimeSpan.FromMinutes(1));
        await Task.Delay(50);
        Assert.Equal(1, _catalog.Calls);
        await UntilAsync(() => _catalog.Calls == 2, TimeSpan.FromMinutes(1));

        await over.CancelAsync();
        await running;

        // A new connection is not a reason to ask again before time.
        using var again = new CancellationTokenSource();
        running = watch.WatchAsync(_catalog, again.Token);
        await Task.Delay(50);
        await again.CancelAsync();
        await running;
        Assert.Equal(2, _catalog.Calls);
    }

    [Fact]
    public async Task A_refused_protocol_waits_until_the_catalogue_admits_it()
    {
        _catalog.Protocol = new(2, 2);
        using var stop = new CancellationTokenSource();

        var waiting = Watch().AwaitSupportAsync(_catalog, Linked, Tick, stop.Token);

        await UntilAsync(() => _catalog.Calls >= 4, TimeSpan.FromHours(1));
        Assert.False(waiting.IsCompleted);
        Assert.Contains("\"minimum\":2", Note("protocolUnsupported")?.Json ?? "", StringComparison.Ordinal);
        _catalog.Protocol = new(1, 1);
        await UntilAsync(() => waiting.IsCompleted, TimeSpan.FromHours(1));
        Assert.Null(await waiting);
    }

    [Fact]
    public async Task A_catalogue_that_admits_the_protocol_at_once_is_not_believed_before_an_interval()
    {
        using var stop = new CancellationTokenSource();

        var waiting = Watch().AwaitSupportAsync(_catalog, Linked, Tick, stop.Token);

        await UntilAsync(() => _catalog.Calls == 1);
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);
        await UntilAsync(() => waiting.IsCompleted, TimeSpan.FromHours(1));
        Assert.Null(await waiting);
    }

    [Fact]
    public async Task A_session_that_is_no_longer_accepted_ends_the_wait_without_more_requests()
    {
        _catalog.Failure = new ProtocolException(HttpStatusCode.BadRequest, "invalid_grant", false, null, null);
        using var stop = new CancellationTokenSource();

        var result = await Watch().AwaitSupportAsync(_catalog, Linked, Tick, stop.Token).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PollResult.RelinkRequired, result);
        Assert.Equal(1, _catalog.Calls);
    }

    [Fact]
    public async Task Linking_again_ends_the_wait()
    {
        _catalog.Protocol = new(2, 2);
        var linked = true;
        using var stop = new CancellationTokenSource();

        var waiting = Watch().AwaitSupportAsync(_catalog, _ => Task.FromResult(Volatile.Read(ref linked)), Tick, stop.Token);
        await UntilAsync(() => _catalog.Calls == 1);
        Volatile.Write(ref linked, false);

        await UntilAsync(() => waiting.IsCompleted, Tick);
        Assert.Null(await waiting);
        Assert.Equal(1, _catalog.Calls);
    }
}

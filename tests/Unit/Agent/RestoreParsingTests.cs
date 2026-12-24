using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0205: what <c>restore</c> refuses before it touches anything, and the dates it takes.</summary>
public sealed class RestoreParsingTests
{
    private sealed class Untouchable : IProcessEnvironment
    {
        public bool IsPrivilegedUser => throw new InvalidOperationException("touched");

        public string MachineId => throw new InvalidOperationException("touched");

        public AgentPaths Paths => throw new InvalidOperationException("touched");

        public void EnterLowPriority() => throw new InvalidOperationException("touched");

        public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) => throw new InvalidOperationException("touched");
    }

    private const string Version = "0199c0de-0000-7000-8000-000000000001";

    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    private Task<int> RunAsync(params string[] args)
    {
        var services = new BackgroundAgentServices(
            new Untouchable(), null!, null!, null!, null!, null!, null!, TimeProvider.System, _ => { });
        return CliApplication.RunAsync(args, new CliContext(services, new BackgroundAgentOptions("p", "1", "linux", "x64"), _out, _error)
        {
            OpenClientState = _ => throw new InvalidOperationException("touched"),
        });
    }

    [Theory]
    [InlineData("--to", "r", "--in-place")]
    [InlineData("--version", Version, "--at", "2026-10-15")]
    [InlineData("--version", "first")]
    [InlineData("--list", "--to", "r")]
    [InlineData("--list", "--in-place")]
    [InlineData("--list", "--overwrite")]
    [InlineData("--list", "--dry-run")]
    [InlineData("--list", "--version", Version)]
    [InlineData("--at", "2026-02-30")]
    [InlineData("--at", "ayer")]
    [InlineData("--to", "")]
    public async Task Options_that_do_not_go_together_exit_with_1_before_anything(params string[] options)
    {
        var exit = await RunAsync(["restore", "Docs/informe.pdf", .. options]);

        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains("--", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Docs/")]
    [InlineData("Docs/../otro")]
    public async Task A_path_that_cannot_be_what_is_asked_exits_with_1(string path)
    {
        var exit = await RunAsync("restore", path, "--version", Version);

        Assert.Equal(CliExit.Usage, exit);
    }

    [Fact]
    public async Task The_help_lists_restore()
    {
        await RunAsync("--help");

        Assert.Contains("restore", _out.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    // The end of the day in Madrid, also on the days the clocks change.
    [InlineData("Europe/Madrid", "2026-10-15", "2026-10-15T21:59:59.999Z")]
    [InlineData("Europe/Madrid", "2026-10-25", "2026-10-25T22:59:59.999Z")]
    [InlineData("Europe/Madrid", "2026-03-29", "2026-03-29T21:59:59.999Z")]
    // Midnight does not exist the next day: the day ends where the next one starts.
    [InlineData("America/Santiago", "2026-09-05", "2026-09-06T03:59:59.999Z")]
    [InlineData("Europe/Madrid", "2026-10-15T10:00:00+02:00", "2026-10-15T08:00:00.000Z")]
    [InlineData("Europe/Madrid", "2026-10-15T10:00:00.5Z", "2026-10-15T10:00:00.500Z")]
    public void At_is_turned_into_an_instant(string zone, string text, string expected)
    {
        var parsed = RestoreAt.TryParse(text, TimeZoneInfo.FindSystemTimeZoneById(zone), out var at);

        Assert.True(parsed, text);
        Assert.Equal(expected, at);
    }

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("2026-10-15T10:00:00")]
    [InlineData("15/10/2026")]
    [InlineData("9999-12-31")]
    public void A_date_that_is_not_one_is_refused(string text) =>
        Assert.False(RestoreAt.TryParse(text, TimeZoneInfo.Utc, out _));
}

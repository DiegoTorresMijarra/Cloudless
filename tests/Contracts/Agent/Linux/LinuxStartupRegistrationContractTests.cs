using System.Diagnostics;
using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Contract.Tests.Agent.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Linux;

[SupportedOSPlatform("linux")]
public sealed class LinuxStartupRegistrationContractTests : StartupRegistrationContractTests
{
    protected override Task<IStartupRegistrationHarness> CreateHarnessAsync() =>
        Task.FromResult<IStartupRegistrationHarness>(new StartupSystemdSandbox());
}

[SupportedOSPlatform("linux")]
public sealed class LinuxStartupRegistrationTests : IDisposable
{
    private const string Unit = "devicecloud-agent.service";

    private readonly StartupSystemdSandbox _sandbox = new();

    private static CancellationToken Ct => CancellationToken.None;

    private LinuxStartupRegistration Registration => (LinuxStartupRegistration)_sandbox.Registration;

    [Fact]
    public async Task Register_writes_the_unit_of_the_user_and_enables_and_starts_it()
    {
        await Registration.RegisterAsync(_sandbox.Executable("agent"), Ct);

        Assert.True(File.Exists(_sandbox.UserUnit), "the unit of the user was not written");
        var lines = await File.ReadAllLinesAsync(_sandbox.UserUnit);
        Assert.Contains($"ExecStart=:\"{_sandbox.Executable("agent").Value}\" run --background", lines);
        foreach (var expected in new[] { "Nice=19", "IOSchedulingClass=idle", "CPUSchedulingPolicy=idle", "Restart=on-failure", "TimeoutStopSec=45" })
            Assert.Contains(expected, lines);
        Assert.True(_sandbox.Systemd.Enabled);
        Assert.True(_sandbox.Systemd.Active);
    }

    [Fact]
    public async Task Unregister_stops_disables_and_removes_the_unit_of_the_user()
    {
        await Registration.RegisterAsync(_sandbox.Executable("agent"), Ct);
        Assert.True(_sandbox.Systemd.Enabled);

        await Registration.UnregisterAsync(Ct);

        Assert.False(File.Exists(_sandbox.UserUnit));
        Assert.False(_sandbox.Systemd.Enabled);
        Assert.False(_sandbox.Systemd.Active);
    }

    [Fact]
    public async Task With_the_unit_of_the_deb_it_is_enabled_without_copying_it()
    {
        _sandbox.InstallSystemUnit("/opt/devicecloud-agent/devicecloud-agent");
        Assert.Equal(StartupRegistrationStatus.NotRegistered, (await Registration.GetStateAsync(Ct)).Status);

        await Registration.RegisterAsync(new LocalPath("/opt/devicecloud-agent/devicecloud-agent"), Ct);

        Assert.False(File.Exists(_sandbox.UserUnit), "the unit of the package was copied");
        Assert.Equal(
            new StartupRegistrationState(StartupRegistrationStatus.Registered, new LocalPath("/opt/devicecloud-agent/devicecloud-agent")),
            await Registration.GetStateAsync(Ct));
    }

    [Fact]
    public async Task A_masked_or_disabled_unit_reports_disabled()
    {
        await Registration.RegisterAsync(_sandbox.Executable("agent"), Ct);
        _sandbox.Systemd.Enabled = false;

        Assert.Equal(StartupRegistrationStatus.Disabled, (await Registration.GetStateAsync(Ct)).Status);
    }

    [Fact]
    public async Task An_executable_of_a_release_is_registered_through_the_current_link()
    {
        var root = Path.Combine(_sandbox.Work, "share", "devicecloud-agent");
        var release = Directory.CreateDirectory(Path.Combine(root, "releases", "1.0.0-abc")).FullName;
        await File.WriteAllTextAsync(Path.Combine(release, "devicecloud-agent"), "x");
        Directory.CreateSymbolicLink(Path.Combine(root, "current"), "releases/1.0.0-abc");

        await Registration.RegisterAsync(new LocalPath(Path.Combine(release, "devicecloud-agent")), Ct);

        Assert.Equal(Path.Combine(root, "current", "devicecloud-agent"), (await Registration.GetStateAsync(Ct)).Executable?.Value);
    }

    [Fact]
    public async Task Without_systemd_of_user_it_is_unavailable_with_a_warning_and_nothing_throws()
    {
        _sandbox.Systemd.Reachable = false;

        await Registration.RegisterAsync(_sandbox.Executable("agent"), Ct);
        var state = await Registration.GetStateAsync(Ct);
        await Registration.UnregisterAsync(Ct);

        Assert.Equal(StartupRegistrationStatus.Unavailable, state.Status);
        Assert.Contains("devicecloud-agent run --background", state.Warning);
        Assert.False(File.Exists(_sandbox.UserUnit));
    }

    [Theory]
    [InlineData("/does/not/exist/systemctl")]
    [InlineData(null)]
    public async Task A_systemctl_that_is_missing_or_never_answers_is_unavailable(string? path)
    {
        if (path is null)
        {
            path = Path.Combine(_sandbox.Work, "slow-systemctl");
            await File.WriteAllTextAsync(path, "#!/bin/sh\nexec sleep 60\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var registration = new LinuxStartupRegistration(new LinuxStartupOptions
        {
            Home = _sandbox.Work,
            SystemUnitPath = Path.Combine(_sandbox.Work, "none"),
            SystemctlPath = path,
            CommandTimeout = TimeSpan.FromSeconds(1),
        });

        var watch = Stopwatch.StartNew();
        var state = await registration.GetStateAsync(Ct);

        Assert.Equal(StartupRegistrationStatus.Unavailable, state.Status);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_failure_of_systemctl_is_reported()
    {
        _sandbox.Systemd.FailEnable = true;

        await Assert.ThrowsAsync<IOException>(() => Registration.RegisterAsync(_sandbox.Executable("agent"), Ct));
    }

    [Fact]
    public async Task The_unit_is_accepted_by_systemd_analyze_when_it_is_there()
    {
        if (!File.Exists("/usr/bin/systemd-analyze"))
            return; // The CI job of the packages verifies the built unit and fails without systemd-analyze.

        var executable = Path.Combine(_sandbox.Work, "with space $x %y", "devicecloud-agent");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.Copy("/bin/true", executable);
        await Registration.RegisterAsync(new LocalPath(executable), Ct);
        Assert.True(File.Exists(_sandbox.UserUnit), "the unit of the user was not written");

        using var process = Process.Start(new ProcessStartInfo("/usr/bin/systemd-analyze", ["verify", "--man=no", _sandbox.UserUnit])
        {
            RedirectStandardError = true,
            Environment = { ["SYSTEMD_LOG_LEVEL"] = "warning" },
        })!;
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        // Other units of the machine may complain; only ours matters.
        Assert.DoesNotContain(Unit, errors);
    }

    public void Dispose() => _sandbox.DisposeAsync().AsTask().GetAwaiter().GetResult();
}

/// <summary>A temporary <c>XDG_CONFIG_HOME</c> and a simulated <c>systemctl --user</c>.</summary>
[SupportedOSPlatform("linux")]
internal sealed class StartupSystemdSandbox : IStartupRegistrationHarness
{
    public StartupSystemdSandbox()
    {
        Work = Directory.CreateTempSubdirectory("dc-startup-").FullName;
        var config = Path.Combine(Work, "config dir");
        UserUnit = Path.Combine(config, "systemd", "user", "devicecloud-agent.service");
        SystemUnit = Path.Combine(Work, "usr-lib", "devicecloud-agent.service");
        Systemd = new SimulatedSystemd(UserUnit, SystemUnit);
        Registration = new LinuxStartupRegistration(new LinuxStartupOptions
        {
            Home = Work,
            Variable = name => name == "XDG_CONFIG_HOME" ? config : null,
            SystemUnitPath = SystemUnit,
            Systemctl = Systemd.RunAsync,
        });
    }

    public string Work { get; }

    public string UserUnit { get; }

    public string SystemUnit { get; }

    public SimulatedSystemd Systemd { get; }

    public IStartupRegistration Registration { get; }

    public LocalPath Executable(string name) => new(Path.Combine(Work, "bin dir", name));

    public void InstallSystemUnit(string executable)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SystemUnit)!);
        File.WriteAllText(SystemUnit, $"[Service]\nExecStart=:\"{executable}\" run --background\n[Install]\nWantedBy=default.target\n");
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(Work, recursive: true);
        return ValueTask.CompletedTask;
    }

    internal sealed class SimulatedSystemd(string userUnit, string systemUnit)
    {
        public bool Reachable { get; set; } = true;

        public bool Enabled { get; set; }

        public bool Active { get; set; }

        public bool FailEnable { get; set; }

        public Task<SystemctlResult?> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
            Task.FromResult<SystemctlResult?>(Run(arguments));

        private SystemctlResult Run(IReadOnlyList<string> arguments)
        {
            Assert.Equal("--user", arguments[0]);
            if (!Reachable)
                return new(1, "Failed to connect to bus: No medium found");

            var exists = File.Exists(userUnit) || File.Exists(systemUnit);
            switch (arguments[1])
            {
                case "show" or "daemon-reload" or "try-restart":
                    return new(0, "");
                case "is-enabled":
                    return !exists ? new(1, "not-found") : Enabled ? new(0, "enabled") : new(1, "disabled");
                case "enable" when exists && !FailEnable:
                    Enabled = true;
                    Active |= arguments.Contains("--now");
                    return new(0, "");
                case "disable" when exists:
                    Enabled = false;
                    Active &= !arguments.Contains("--now");
                    return new(0, "");
                default:
                    return new(1, "failed");
            }
        }
    }
}

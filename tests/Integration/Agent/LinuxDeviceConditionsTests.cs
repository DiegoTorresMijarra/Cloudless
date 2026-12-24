using System.Diagnostics;
using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Linux;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>A folder that is the whole PATH, with an <c>nmcli</c> script in it.</summary>
[SupportedOSPlatform("linux")]
internal sealed class FakeNmcli : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dc-nmcli-").FullName;

    public FakeNmcli(string? output, int exitCode = 0, string before = "")
    {
        if (output is null)
            return;
        File.WriteAllText(Path.Combine(_folder, "data"), output);
        var script = Path.Combine(_folder, "nmcli");
        File.WriteAllText(script,
            $"#!/bin/sh\n{before}\nprintf '%s\\n' \"$LC_ALL\" \"$@\" > '{_folder}/call'\n/bin/cat '{_folder}/data'\nexit {exitCode}\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public LinuxDeviceConditionsOptions Options => new() { Variable = name => name == "PATH" ? _folder : null };

    public LinuxDeviceConditionsOptions WithTimeout(TimeSpan timeout) =>
        new() { Variable = Options.Variable, NmcliTimeout = timeout };

    public string[] Call => File.ReadAllLines(Path.Combine(_folder, "call"));

    public string PidFile => Path.Combine(_folder, "pid");

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}

/// <summary>Power and network over a simulated <c>power_supply</c> and <c>nmcli</c> (agente-pc.md 2.4).</summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxDeviceConditionsTests : IDisposable
{
    private readonly string _supplies = Directory.CreateTempSubdirectory("dc-power-").FullName;

    public void Dispose() => Directory.Delete(_supplies, recursive: true);

    [Theory]
    [InlineData("yes", ConditionState.NotMet)]
    [InlineData("yes (guessed)", ConditionState.NotMet)]
    [InlineData("no", ConditionState.Met)]
    [InlineData("no (guessed)", ConditionState.Met)]
    [InlineData("unknown", ConditionState.Unknown)]
    [InlineData("tal vez", ConditionState.Unknown)]
    public async Task The_metered_mark_of_the_connection_with_a_gateway_decides(string metered, ConditionState expected)
    {
        using var nmcli = new FakeNmcli(
            $"GENERAL.METERED:{metered}\nIP4.GATEWAY:10.0.0.1\n\nGENERAL.METERED:unknown\nIP4.GATEWAY:\n");

        Assert.Equal(expected, await Network(nmcli.Options));
        Assert.Equal(["C", "-t", "-f", "GENERAL.METERED,IP4.GATEWAY,IP6.GATEWAY", "dev", "show"], nmcli.Call);
    }

    [Theory]
    [InlineData("GENERAL.METERED:no\nIP4.GATEWAY:\nIP6.GATEWAY:fe80\\:\\:1\n", ConditionState.Met)]
    [InlineData("GENERAL.METERED:no\nIP4.GATEWAY:10.0.0.1\n\nGENERAL.METERED:no\nIP4.GATEWAY:10.0.1.1\n", ConditionState.Unknown)]
    [InlineData("GENERAL.METERED:no\nIP4.GATEWAY:\n", ConditionState.Unknown)]
    [InlineData("Error: NetworkManager is not running.\n", ConditionState.Unknown)]
    [InlineData("", ConditionState.Unknown)]
    public async Task Only_one_connection_with_a_gateway_gives_an_answer(string output, ConditionState expected)
    {
        using var nmcli = new FakeNmcli(output);

        Assert.Equal(expected, await Network(nmcli.Options));
    }

    [Fact]
    public async Task A_failed_nmcli_says_nothing()
    {
        using var nmcli = new FakeNmcli("GENERAL.METERED:yes\nIP4.GATEWAY:10.0.0.1\n", exitCode: 8);

        Assert.Equal(ConditionState.Unknown, await Network(nmcli.Options));
    }

    [Fact]
    public async Task Without_nmcli_the_network_is_unknown()
    {
        using var nmcli = new FakeNmcli(null);

        Assert.Equal(ConditionState.Unknown, await Network(nmcli.Options));
    }

    [Fact]
    public async Task An_nmcli_that_hangs_is_killed_and_says_nothing()
    {
        using var nmcli = new FakeNmcli("GENERAL.METERED:yes\nIP4.GATEWAY:10.0.0.1\n", before: "echo $$ > \"${0%/*}/pid\"; exec /bin/sleep 60");
        var watch = Stopwatch.StartNew();

        Assert.Equal(ConditionState.Unknown, await Network(nmcli.WithTimeout(TimeSpan.FromSeconds(1))));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
        var pid = File.ReadAllText(nmcli.PidFile).Trim();
        // The kill is not waited for: it takes a moment on a busy machine, far less than the sleep would.
        while (IsAlive(pid) && watch.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(20);
        Assert.False(IsAlive(pid));
    }

    // Gone, or a zombie about to be reaped, counts as dead.
    private static bool IsAlive(string pid)
    {
        try
        {
            return !File.ReadAllText($"/proc/{pid}/stat").Contains(") Z ");
        }
        catch (IOException)
        {
            return false;
        }
    }

    [Fact]
    public async Task A_cancellation_of_the_caller_is_not_an_unknown_network()
    {
        using var nmcli = new FakeNmcli("", before: "exec /bin/sleep 60");
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new LinuxDeviceConditions(nmcli.Options).IsOnUnmeteredNetworkAsync(cancel.Token));
    }

    [Theory]
    // A desktop: nothing, or only USB-C ports without anything plugged.
    [InlineData("", ConditionState.Met)]
    [InlineData("ucsi:type=USB,online=0", ConditionState.Met)]
    [InlineData("AC:type=Mains,online=1;BAT0:type=Battery,status=Charging", ConditionState.Met)]
    [InlineData("AC:type=Mains,online=0;BAT0:type=Battery,status=Discharging", ConditionState.NotMet)]
    [InlineData("AC:type=Mains,online=0;ucsi:type=USB,online=1;BAT0:type=Battery,status=Charging", ConditionState.Met)]
    [InlineData("AC0:type=Mains,online=0;AC1:type=Mains,online=1;BAT0:type=Battery", ConditionState.Met)]
    // The battery of a mouse is not the battery of the PC.
    [InlineData("hid:type=Battery,scope=Device,status=Discharging", ConditionState.Met)]
    [InlineData("AC:type=Mains,online=0;BAT0:type=Battery;hid:type=USB,scope=Device,online=1", ConditionState.NotMet)]
    // Only the battery is listed.
    [InlineData("BAT0:type=Battery,status=Discharging", ConditionState.NotMet)]
    [InlineData("BAT0:type=Battery,status=Full", ConditionState.Met)]
    [InlineData("BAT0:type=Battery,status=Unknown", ConditionState.Unknown)]
    // Unreadable data.
    [InlineData("AC:online=0;BAT0:type=Battery", ConditionState.Unknown)]
    [InlineData("AC:type=Mains;BAT0:type=Battery", ConditionState.Unknown)]
    [InlineData("AC:type=Mains,online=?;BAT0:type=Battery", ConditionState.Unknown)]
    public async Task The_power_supplies_say_whether_the_PC_is_plugged_in(string supplies, ConditionState expected)
    {
        foreach (var supply in supplies.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var (name, values) = (supply.Split(':')[0], supply.Split(':')[1]);
            var folder = Directory.CreateDirectory(Path.Combine(_supplies, name)).FullName;
            foreach (var value in values.Split(','))
                File.WriteAllText(Path.Combine(folder, value.Split('=')[0]), value.Split('=')[1] + "\n");
        }

        Assert.Equal(expected, await Power(_supplies));
    }

    [Fact]
    public async Task Without_power_supply_information_the_power_is_unknown() =>
        Assert.Equal(ConditionState.Unknown, await Power(Path.Combine(_supplies, "missing")));

    private static Task<ConditionState> Network(LinuxDeviceConditionsOptions options) =>
        new LinuxDeviceConditions(options).IsOnUnmeteredNetworkAsync(CancellationToken.None);

    private static Task<ConditionState> Power(string path) =>
        new LinuxDeviceConditions(new() { PowerSupplyPath = path }).IsOnExternalPowerAsync(CancellationToken.None);
}

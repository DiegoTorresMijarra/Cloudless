using DeviceCloud.Backup.Application.Devices;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Agents;

public sealed class CapturingDiagnostics : IAgentHeaderDiagnostics
{
    public List<Guid> Warnings { get; } = [];
    public void Malformed(Guid deviceId) => Warnings.Add(deviceId);
    public void RejectionNotRecorded(Guid deviceId, Exception exception) => throw new InvalidOperationException("unexpected", exception);
}

public sealed class AgentInfoTests
{
    [Theory]
    [InlineData("devicecloud-agent-pc/1.4.2 (windows; x64)", "devicecloud-agent-pc", "1.4.2", "windows", "x64")]
    [InlineData("devicecloud-agent-pc/2.0.0-rc.1 (linux; arm64)", "devicecloud-agent-pc", "2.0.0-rc.1", "linux", "arm64")]
    [InlineData("devicecloud-android/0.1.0-alpha-2.x (android; arm64)", "devicecloud-android", "0.1.0-alpha-2.x", "android", "arm64")]
    [InlineData("devicecloud-android/1.0.0 (android; arm)", "devicecloud-android", "1.0.0", "android", "arm")]
    [InlineData("devicecloud-android/1.0.0 (android; x86)", "devicecloud-android", "1.0.0", "android", "x86")]
    [InlineData("devicecloud-android/1.0.0 (android; x64)", "devicecloud-android", "1.0.0", "android", "x64")]
    public void A_well_formed_header_is_read(string header, string product, string version, string os, string arch) =>
        Assert.Equal(new AgentInfo(product, version, os, arch), AgentInfo.Parse(header));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("foo bar")]
    [InlineData("otro/1.0.0 (linux; x64)")]
    [InlineData("devicecloud-agent-pc/1.4 (linux; x64)")]
    [InlineData("devicecloud-agent-pc/01.4.2 (linux; x64)")]
    [InlineData("devicecloud-agent-pc/1.4.2+build5 (linux; x64)")]
    [InlineData("devicecloud-agent-pc/1.4.2-rc..1 (linux; x64)")]
    [InlineData("devicecloud-agent-pc/1.4.2-01 (linux; x64)")]
    [InlineData("devicecloud-agent-pc/1.4.2 (macos; x64)")]
    [InlineData("devicecloud-agent-pc/1.4.2 (linux; x86)")]
    [InlineData("devicecloud-agent-pc/1.4.2 (linux; arm)")]
    [InlineData("devicecloud-android/1.0.0 (android; mips)")]
    [InlineData("devicecloud-agent-pc/1.4.2 (linux;x64)")]
    [InlineData("devicecloud-agent-pc/1.4.2 (linux; x64) extra")]
    [InlineData("devicecloud-agent-pc/1.4.2 (linux; x64)\n")]
    public void A_malformed_header_is_not_read(string? header) => Assert.Null(AgentInfo.Parse(header));

    [Fact]
    public void A_header_longer_than_128_characters_is_not_read()
    {
        string Header(int length) => $"devicecloud-agent-pc/1.0.0-{new string('a', length - "devicecloud-agent-pc/1.0.0- (linux; x64)".Length)} (linux; x64)";
        Assert.NotNull(AgentInfo.Parse(Header(128)));
        Assert.Null(AgentInfo.Parse(Header(129)));
    }

    [Fact]
    public void A_malformed_header_is_warned_about_once_an_hour_per_Device()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var log = new CapturingDiagnostics();
        var reader = new AgentHeaderReader(clock, log);
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());

        reader.Read(a, "foo bar");
        reader.Read(a, "foo bar");
        reader.Read(b, "foo bar");
        Assert.Equal([a, b], log.Warnings);

        clock.Advance(TimeSpan.FromHours(1));
        reader.Read(a, "foo bar");
        Assert.Equal([a, b, a], log.Warnings);
    }

    [Fact]
    public void An_absent_header_is_not_warned_about()
    {
        var log = new CapturingDiagnostics();
        var reader = new AgentHeaderReader(new FakeClock(DateTimeOffset.UnixEpoch), log);
        reader.Read(Guid.NewGuid(), null);
        reader.Read(Guid.NewGuid(), "");
        Assert.Empty(log.Warnings);
    }
}

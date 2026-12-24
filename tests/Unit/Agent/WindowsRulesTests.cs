using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using DeviceCloud.Agent.Pc.Core.Platform;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class WindowsRulesTests
{
    private static readonly XNamespace Task = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private static readonly LocalPath Executable = new(@"C:\Users\Ana & <Co>\AppData\Local\Programs\DeviceCloud Agent\devicecloud-agent.exe");
    private const string Launcher = @"C:\Windows\System32\conhost.exe";
    private const string Sid = "S-1-5-21-1-2-3-1001";

    [Theory]
    [InlineData(0, ConditionState.NotMet)]
    [InlineData(1, ConditionState.Met)]
    [InlineData(2, ConditionState.Unknown)]
    [InlineData(255, ConditionState.Unknown)]
    public void The_ac_line_status_tells_external_power(byte status, ConditionState expected) =>
        Assert.Equal(expected, WindowsConditions.ExternalPower(status));

    [Theory]
    [InlineData(null, ConditionState.Unknown)] // no connection profile
    [InlineData(0, ConditionState.Unknown)]
    [InlineData(1, ConditionState.Met)] // Unrestricted
    [InlineData(2, ConditionState.NotMet)] // Fixed
    [InlineData(3, ConditionState.NotMet)] // Variable
    public void Only_an_unrestricted_connection_is_unmetered(int? cost, ConditionState expected) =>
        Assert.Equal(expected, WindowsConditions.Unmetered(cost));

    [Theory]
    [InlineData("S-1-1-0", 0x1200a9u, CredentialStoreIssue.ReadableByOthers)] // Everyone, read and execute
    [InlineData("S-1-5-32-545", 0x80000000u, CredentialStoreIssue.ReadableByOthers)] // Users, generic read
    [InlineData("S-1-5-11", 0x1301bfu, CredentialStoreIssue.WritableByOthers)] // Authenticated Users, modify
    [InlineData("S-1-5-32-545", 0x4u, CredentialStoreIssue.WritableByOthers)] // add subfolder
    [InlineData("S-1-1-0", 0x10000000u, CredentialStoreIssue.WritableByOthers)] // generic all
    [InlineData("S-1-5-32-545", 0x100080u, null)] // only attributes and synchronize
    [InlineData("S-1-5-18", 0x1f01ffu, null)] // SYSTEM
    [InlineData("S-1-5-32-544", 0x1f01ffu, null)] // Administrators
    [InlineData(Sid, 0x1f01ffu, null)]
    public void Only_the_shared_groups_of_windows_expose_a_folder(string sid, uint mask, CredentialStoreIssue? expected) =>
        Assert.Equal(expected, WindowsAccess.Exposure(sid, mask));

    [Fact]
    public void The_task_is_hidden_runs_at_logon_of_this_user_without_elevation_and_restarts_on_failure()
    {
        var task = XDocument.Parse(WindowsStartupTask.Xml(Sid, Launcher, Executable)).Root!;

        string Value(params string[] path) =>
            path.Aggregate((XElement?)task, (e, name) => e?.Element(Task + name))?.Value ?? "(missing)";

        Assert.Equal(Sid, Value("Triggers", "LogonTrigger", "UserId"));
        Assert.Equal(Sid, Value("Principals", "Principal", "UserId"));
        Assert.Equal("InteractiveToken", Value("Principals", "Principal", "LogonType"));
        Assert.Equal("LeastPrivilege", Value("Principals", "Principal", "RunLevel"));
        Assert.Equal("true", Value("Settings", "Hidden"));
        Assert.Equal("PT1M", Value("Settings", "RestartOnFailure", "Interval"));
        Assert.Equal("3", Value("Settings", "RestartOnFailure", "Count"));
        Assert.Equal("PT0S", Value("Settings", "ExecutionTimeLimit"));
        Assert.Equal("false", Value("Settings", "DisallowStartIfOnBatteries"));
        Assert.Equal("false", Value("Settings", "StopIfGoingOnBatteries"));
        Assert.Equal("IgnoreNew", Value("Settings", "MultipleInstancesPolicy"));
        Assert.Equal(Launcher, Value("Actions", "Exec", "Command"));
        Assert.Equal($"--headless \"{Executable}\" run --background", Value("Actions", "Exec", "Arguments"));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void A_registered_task_gives_back_its_executable_and_whether_it_is_enabled(string enabled, bool expected)
    {
        var xml = XDocument.Parse(WindowsStartupTask.Xml(Sid, Launcher, Executable));
        xml.Root!.Element(Task + "Settings")?.SetElementValue(Task + "Enabled", enabled);

        Assert.Equal((Executable, expected), WindowsStartupTask.Read(xml.ToString()));
    }

    [Fact]
    public void The_run_key_command_line_quotes_and_gives_back_the_executable()
    {
        var line = WindowsStartupTask.CommandLine(Launcher, Executable);

        Assert.Equal($"\"{Launcher}\" --headless \"{Executable}\" run --background", line);
        Assert.Equal(Executable, WindowsStartupTask.ExecutableOf(line));
        Assert.Null(WindowsStartupTask.ExecutableOf("something else"));
    }

    [Fact]
    public void The_shell_receives_the_path_ended_by_two_nulls() =>
        Assert.Equal("C:\\a b\0\0".ToCharArray(), WindowsShell.PathList(new LocalPath(@"C:\a b")));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_recycle_record_names_the_original_path(long version)
    {
        const string path = @"C:\Users\ana\año.txt";
        var name = Encoding.Unicode.GetBytes(path + "\0");
        var record = new byte[version == 1 ? 24 + 520 : 28 + name.Length];
        BinaryPrimitives.WriteInt64LittleEndian(record, version);
        if (version == 2)
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(24), path.Length + 1);
        name.CopyTo(record, version == 1 ? 24 : 28);

        Assert.Equal(path, WindowsShell.RecycledPath(record));
        Assert.Null(WindowsShell.RecycledPath(record.AsSpan(0, 20)));
    }
}

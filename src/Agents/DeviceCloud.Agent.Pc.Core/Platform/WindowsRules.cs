namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>How the Windows power and network answers read as conditions. Free of Windows APIs.</summary>
public static class WindowsConditions
{
    public static ConditionState ExternalPower(byte acLineStatus) => ConditionState.Unknown;

    public static ConditionState Unmetered(int? networkCostType) => ConditionState.Unknown;
}

/// <summary>What an allow entry of a Windows ACL exposes of a private folder.</summary>
public static class WindowsAccess
{
    public static CredentialStoreIssue? Exposure(string sid, uint mask) => null;
}

/// <summary>The scheduled task and the command line that start the agent at logon (agente-pc.md 2.4).</summary>
public static class WindowsStartupTask
{
    public const string Name = "DeviceCloud Agent";

    public static string Xml(string userSid, string launcher, LocalPath executable) => "<Task />";

    public static string Arguments(LocalPath executable) => "";

    public static string CommandLine(string launcher, LocalPath executable) => "";

    public static (LocalPath? Executable, bool Enabled) Read(string xml) => (null, false);

    public static LocalPath? ExecutableOf(string commandLine) => null;
}

/// <summary>The buffers and records the Windows shell and its Recycle Bin use.</summary>
public static class WindowsShell
{
    public static char[] PathList(LocalPath path) => [];

    public static string? RecycledPath(ReadOnlySpan<byte> record) => null;
}

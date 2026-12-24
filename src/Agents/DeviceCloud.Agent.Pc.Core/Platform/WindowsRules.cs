using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;

namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>How the Windows power and network answers read as conditions. Free of Windows APIs.</summary>
public static class WindowsConditions
{
    /// <summary><c>ACLineStatus</c> of <c>GetSystemPowerStatus</c>: 0 offline, 1 online, 255 unknown.</summary>
    public static ConditionState ExternalPower(byte acLineStatus) => acLineStatus switch
    {
        0 => ConditionState.NotMet,
        1 => ConditionState.Met,
        _ => ConditionState.Unknown,
    };

    /// <summary><c>NetworkCostType</c>: 0 unknown, 1 unrestricted, 2 fixed, 3 variable; null without a profile.</summary>
    public static ConditionState Unmetered(int? networkCostType) => networkCostType switch
    {
        1 => ConditionState.Met,
        2 or 3 => ConditionState.NotMet,
        _ => ConditionState.Unknown,
    };
}

/// <summary>What an allow entry of a Windows ACL exposes of a private folder.</summary>
public static class WindowsAccess
{
    // Write data, append, write extended attributes, delete child, write attributes, delete, change
    // permissions, take ownership, generic all and generic write.
    private const uint Write = 0x2 | 0x4 | 0x10 | 0x40 | 0x100 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000;
    private const uint Read = 0x1 | 0x80000000; // read data or list, and generic read

    /// <summary>Null unless <paramref name="sid"/> is Everyone, Users or Authenticated Users and reads or writes.</summary>
    public static CredentialStoreIssue? Exposure(string sid, uint mask)
    {
        if (sid is not ("S-1-1-0" or "S-1-5-32-545" or "S-1-5-11"))
            return null;

        if ((mask & Write) != 0)
            return CredentialStoreIssue.WritableByOthers;

        return (mask & Read) != 0 ? CredentialStoreIssue.ReadableByOthers : null;
    }
}

/// <summary>The scheduled task and the command line that start the agent at logon (agente-pc.md 2.4).</summary>
public static class WindowsStartupTask
{
    public const string Name = "DeviceCloud Agent";

    private const string Headless = "--headless \"";
    private const string Run = "\" run --background";

    private static readonly XNamespace Schema = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <param name="userSid">The only user whose logon starts the task, and who it runs as, without elevation.</param>
    /// <param name="launcher"><c>conhost.exe</c>, which runs the console agent without a window.</param>
    public static string Xml(string userSid, string launcher, LocalPath executable)
    {
        static XElement E(string name, params object[] content) => new(Schema + name, content);

        return E(
            "Task",
            new XAttribute("version", "1.2"),
            E("RegistrationInfo", E("Description", "Copias de seguridad de Device Cloud")),
            E("Triggers", E("LogonTrigger", E("Enabled", "true"), E("UserId", userSid))),
            E(
                "Principals",
                E(
                    "Principal",
                    new XAttribute("id", "Author"),
                    E("UserId", userSid),
                    E("LogonType", "InteractiveToken"),
                    E("RunLevel", "LeastPrivilege"))),
            E(
                "Settings",
                E("MultipleInstancesPolicy", "IgnoreNew"),
                E("DisallowStartIfOnBatteries", "false"),
                E("StopIfGoingOnBatteries", "false"),
                E("StartWhenAvailable", "true"),
                E("Enabled", "true"),
                E("Hidden", "true"),
                E("ExecutionTimeLimit", "PT0S"),
                E("RestartOnFailure", E("Interval", "PT1M"), E("Count", "3"))),
            E(
                "Actions",
                new XAttribute("Context", "Author"),
                E("Exec", E("Command", launcher), E("Arguments", Arguments(executable))))).ToString();
    }

    public static string Arguments(LocalPath executable) => $"{Headless}{executable.Value}{Run}";

    /// <summary>The value of the <c>Run</c> key.</summary>
    public static string CommandLine(string launcher, LocalPath executable) => $"\"{launcher}\" {Arguments(executable)}";

    /// <summary>The executable and the enabled setting of the XML of a registered task.</summary>
    public static (LocalPath? Executable, bool Enabled) Read(string xml)
    {
        var task = XDocument.Parse(xml).Root;
        var arguments = task?.Element(Schema + "Actions")?.Element(Schema + "Exec")?.Element(Schema + "Arguments");
        var enabled = task?.Element(Schema + "Settings")?.Element(Schema + "Enabled")?.Value;
        return (arguments is null ? null : ExecutableOf(arguments.Value), enabled != "false");
    }

    /// <summary>Null if the command line is not one this class writes. Windows paths have no quotes.</summary>
    public static LocalPath? ExecutableOf(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var start = commandLine.IndexOf(Headless, StringComparison.Ordinal);
        if (start < 0 || !commandLine.EndsWith(Run, StringComparison.Ordinal))
            return null;

        start += Headless.Length;
        var length = commandLine.Length - Run.Length - start;
        return length > 0 ? new LocalPath(commandLine.Substring(start, length)) : null;
    }
}

/// <summary>The buffers and records the Windows shell and its Recycle Bin use.</summary>
public static class WindowsShell
{
    /// <summary>A <c>pFrom</c> list: each path ends with a null, and the list with another.</summary>
    public static char[] PathList(LocalPath path) => (path.Value + "\0\0").ToCharArray();

    /// <summary>The original path in a <c>$I</c> record of the Recycle Bin, or null if it is not one.</summary>
    public static string? RecycledPath(ReadOnlySpan<byte> record)
    {
        if (record.Length < 28)
            return null;

        // Version 1 has a fixed field after the header; version 2, a length before the text.
        var start = BinaryPrimitives.ReadInt64LittleEndian(record) switch { 1 => 24, 2 => 28, _ => 0 };
        if (start == 0)
            return null;

        var text = Encoding.Unicode.GetString(record[start..]);
        var end = text.IndexOf('\0', StringComparison.Ordinal);
        return end > 0 ? text[..end] : null;
    }
}

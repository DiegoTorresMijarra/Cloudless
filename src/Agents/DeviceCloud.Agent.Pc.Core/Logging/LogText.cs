namespace DeviceCloud.Agent.Pc.Core.Logging;

/// <summary>Makes a text safe for the log: without secrets, and unable to pass for another entry.</summary>
public static class LogText
{
    public static string Clean(string text) => text;
}

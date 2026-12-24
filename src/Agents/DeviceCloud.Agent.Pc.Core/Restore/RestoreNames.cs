using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Restore;

/// <summary>Names that come from the server, turned into names of this platform (agente-pc.md 9).</summary>
public static class RestoreNames
{
    public static string Sanitize(string name, PathRules rules) => name;

    /// <summary><c>base (n).ext</c>, shortening the base if it does not fit.</summary>
    public static string WithSuffix(string name, int number, PathRules rules) => name;
}

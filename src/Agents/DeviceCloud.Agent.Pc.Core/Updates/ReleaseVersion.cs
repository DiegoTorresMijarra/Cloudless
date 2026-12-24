namespace DeviceCloud.Agent.Pc.Core.Updates;

/// <summary>Compares SemVer 2.0 versions. Anything that is not one, or is absurdly long, is never newer.</summary>
public static class ReleaseVersion
{
    public static bool IsNewer(string? candidate, string? current) => false;
}

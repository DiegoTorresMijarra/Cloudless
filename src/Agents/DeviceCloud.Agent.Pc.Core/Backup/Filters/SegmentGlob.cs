namespace DeviceCloud.Agent.Pc.Core.Backup.Filters;

/// <summary>The comparison of the patterns the library cannot express, those with '?' (agente-pc.md 4.3).</summary>
public sealed class SegmentGlob
{
    private SegmentGlob()
    {
    }

    public static SegmentGlob Parse(string pattern, bool ignoreCase) => new();

    public bool IsMatch(string relativePath) => false;
}

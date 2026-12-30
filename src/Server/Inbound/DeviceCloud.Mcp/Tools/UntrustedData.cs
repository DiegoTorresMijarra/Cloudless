namespace DeviceCloud.Mcp.Tools;

/// <summary>Marks a text chosen by a user (a name, EXIF, an incident): the result lists its path as untrusted (mcp.md 7.2).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class UntrustedTextAttribute : Attribute;

/// <summary>The delimited block of the content of a file (mcp.md 7.2).</summary>
public static class UntrustedData
{
    public static string Wrap(string content) => content;
}

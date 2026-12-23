namespace DeviceCloud.Backup.Domain;

/// <summary>The program that talks for a Device, read from <c>DeviceCloud-Agent: product/version (os; arch)</c> (protocolo-backup.md 8.2).</summary>
public sealed record AgentInfo(string Product, string Version, string Os, string Arch)
{
    public const int MaxHeaderLength = 128;

    /// <summary>Null for a header that is absent or malformed.</summary>
    public static AgentInfo? Parse(string? header) => null;
}

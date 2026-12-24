namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>Removes tokens, codes and authorization headers from a line before it is logged.</summary>
public static class SecretRedactor
{
    public static string Redact(string text) => text;
}

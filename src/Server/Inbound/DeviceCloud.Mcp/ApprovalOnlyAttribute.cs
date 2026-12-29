namespace DeviceCloud.Mcp;

/// <summary>A tool of mcp.md 4.5: it never acts by itself, it only creates an approval request.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ApprovalOnlyAttribute : Attribute;

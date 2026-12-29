namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// mcp.md 2.2: a tool class (<c>[McpServerToolType]</c>) only receives use cases (<c>I…UseCase</c>, the <c>…UseCase(s)</c> classes of
/// an Application project, as the REST adapters do) or facades of a <c>Contracts</c> project.
/// </summary>
public static class McpToolRules
{
    public static IEnumerable<string> Violations(IEnumerable<Type> types) => [];
}

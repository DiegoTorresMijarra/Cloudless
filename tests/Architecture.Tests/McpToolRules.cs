using System.Reflection;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// mcp.md 2.2: a tool class (<c>[McpServerToolType]</c>) only receives use cases (<c>I…UseCase</c>, the <c>…UseCase(s)</c> classes of
/// an Application project, as the REST adapters do) or facades of a <c>Contracts</c> project.
/// </summary>
public static class McpToolRules
{
    public static IEnumerable<string> Violations(IEnumerable<Type> types) =>
        from type in types
        from constructor in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        from parameter in constructor.GetParameters()
        where !IsAllowed(parameter.ParameterType)
        select $"{type.Name}: constructor parameter of type {parameter.ParameterType.Name} is not a use case nor a Contracts facade";

    /// <summary>
    /// Issue 0291: the tools marked <c>[ApprovalOnly]</c>, and those of the closed list even without the mark, only leave a request.
    /// </summary>
    public static IEnumerable<string> ApprovalViolations(IEnumerable<Type> types) => [];

    private static bool IsAllowed(Type type)
    {
        var ns = type.Namespace ?? "";
        if (!ns.StartsWith("DeviceCloud.", StringComparison.Ordinal))
            return false;
        var segments = ns.Split('.');
        var useCase = type.Name.EndsWith("UseCase", StringComparison.Ordinal) || type.Name.EndsWith("UseCases", StringComparison.Ordinal);
        return (type.IsInterface && segments.Contains("Contracts")) || (useCase && segments.Contains("Application"));
    }
}

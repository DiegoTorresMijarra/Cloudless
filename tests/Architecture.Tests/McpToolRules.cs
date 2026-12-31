using System.Reflection;
using System.Runtime.CompilerServices;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Mcp;
using ModelContextProtocol.Server;
using Mono.Cecil;
using Mono.Cecil.Cil;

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

    /// <summary>mcp.md and ADR-0037: the tools that never execute, whatever the class says about them.</summary>
    private static readonly HashSet<string> ClosedList = new(StringComparer.Ordinal)
    {
        "set_acl", "issue_token", "manage_user", "configure_replication",
        "create_backup_job", "update_backup_job", "delete_backup_job", "cancel_backup_run",
    };

    /// <summary>The calls into the product that such a tool may make besides asking: they only read who is calling.</summary>
    private static readonly HashSet<string> ReadOnlyCalls = new(StringComparer.Ordinal)
    {
        "IAuthorizationService.AuthorizeAsync", "ICurrentPrincipalAccessor.get_Current", "IIdentitySettings.get_Current",
    };

    /// <summary>
    /// Issue 0291: the tools marked <c>[ApprovalOnly]</c>, and those of the closed list even without the mark, only leave a request.
    /// The IL of each one is followed through everything its own assembly declares (helpers, lambdas, state machines); out of it,
    /// the only call that does something is <see cref="IApprovalsFacade.RequestAsync"/>, and it has to be there.
    /// </summary>
    public static IEnumerable<string> ApprovalViolations(IEnumerable<Type> types)
    {
        foreach (var type in types)
        {
            using var module = ModuleDefinition.ReadModule(type.Assembly.Location);
            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var tool = method.GetCustomAttribute<McpServerToolAttribute>()?.Name;
                var marked = method.GetCustomAttribute<ApprovalOnlyAttribute>() is not null;
                if (tool is null || (!marked && !ClosedList.Contains(tool)))
                    continue;

                if (!marked)
                    yield return $"{tool}: is in the closed list and does not carry [ApprovalOnly]";

                var asks = false;
                foreach (var call in CallsOutOfTheModule((MethodDefinition)module.LookupToken(method.MetadataToken)))
                {
                    var declaring = call.DeclaringType;
                    var ns = Outermost(declaring).Namespace;
                    if (!ns.StartsWith("DeviceCloud.", StringComparison.Ordinal))
                        continue;
                    var name = $"{declaring.Name}.{call.Name}";
                    if (name == $"{nameof(IApprovalsFacade)}.{nameof(IApprovalsFacade.RequestAsync)}")
                        asks = true;
                    else if (!ReadOnlyCalls.Contains(name) && DoesSomething(declaring, call.Name, ns))
                        yield return $"{tool}: calls {name}";
                }

                if (!asks)
                    yield return $"{tool}: never calls {nameof(IApprovalsFacade)}.{nameof(IApprovalsFacade.RequestAsync)}";
            }
        }
    }

    /// <summary>
    /// A service (an interface) or anything of an Application or Infrastructure project. The data of a Contracts project is not, nor
    /// is reading a property of a class (the settings snapshot, for one).
    /// </summary>
    private static bool DoesSomething(TypeReference type, string method, string ns)
    {
        if (type.Resolve() is { IsInterface: true })
            return true;
        var segments = ns.Split('.');
        return !method.StartsWith("get_", StringComparison.Ordinal)
            && (segments.Contains("Application") || segments.Contains("Infrastructure"));
    }

    private static TypeReference Outermost(TypeReference type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    private static IEnumerable<MethodReference> CallsOutOfTheModule(MethodDefinition root)
    {
        var seen = new HashSet<MethodDefinition>();
        var pending = new Stack<MethodDefinition>([root]);
        while (pending.TryPop(out var method))
        {
            if (!seen.Add(method))
                continue;

            var stateMachines = method.CustomAttributes
                .Where(a => a.AttributeType.Name is nameof(AsyncStateMachineAttribute) or nameof(IteratorStateMachineAttribute)
                    or nameof(AsyncIteratorStateMachineAttribute))
                .Select(a => ((TypeReference)a.ConstructorArguments[0].Value).Resolve());
            foreach (var next in stateMachines.SelectMany(t => t.Methods))
                pending.Push(next);

            if (!method.HasBody)
                continue;

            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.Operand is not MethodReference called)
                    continue;
                if (Outermost(called.DeclaringType).Scope == root.Module && called.Resolve() is { } local)
                    pending.Push(local);
                else
                    yield return called;
            }
        }
    }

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

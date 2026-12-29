namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Project-level dependency rules (ADR-0002). Evaluated on the csproj ProjectReference graph, so they have teeth
/// even while the assemblies are still empty. The type-level equivalents live in <see cref="TypeDependencyRules"/>.
/// </summary>
public static class ProjectDependencyRules
{
    /// <summary>Returns null when the dependency is allowed, otherwise the reason it is forbidden.</summary>
    public static string? Check(Component from, Component to)
    {
        if (to.Kind == ComponentKind.Host)
            return "nothing may reference DeviceCloud.Host (composition root)";

        switch (from.Kind)
        {
            case ComponentKind.ModuleLayer:
                return CheckModuleLayer(from, to);

            case ComponentKind.Inbound:
                // Inbound adapters only call use cases (Application) and public Contracts.
                if (to.Kind == ComponentKind.ModuleLayer && to.Layer is Layer.Domain or Layer.Infrastructure)
                    return "inbound adapters may only call Application and Contracts of a module";
                if (to.Kind is ComponentKind.Adapter or ComponentKind.Inbound or ComponentKind.Agent)
                    return "inbound adapters must not depend on outbound or other inbound adapters";
                // mcp.md 2.2: the MCP adapter defines its own shapes.
                if (from.Name == "DeviceCloud.Mcp" && to.Kind == ComponentKind.SharedContracts)
                    return "the MCP adapter may only reference Application and Contracts of the modules";
                return null;

            case ComponentKind.Adapter:
                if (to.Kind is ComponentKind.Inbound or ComponentKind.Adapter or ComponentKind.Agent)
                    return "outbound adapters must not depend on inbound or other adapters";
                if (to.Kind == ComponentKind.ModuleLayer)
                {
                    if (to.Layer == Layer.Infrastructure)
                        return "adapters implement ports from Application; they must not use Infrastructure";
                    if (to.Module != from.Module && to.Layer != Layer.Contracts)
                        return $"adapter of module {from.Module} may reference only Contracts of module {to.Module}";
                }
                return null;

            case ComponentKind.Agent:
                return CheckAgent(from, to);

            case ComponentKind.SharedClient:
            case ComponentKind.SharedContracts:
                return to.Kind is ComponentKind.SharedContracts && from.Kind == ComponentKind.SharedClient
                    ? null
                    : "shared projects must not depend on server projects";

            default:
                return null; // Host (composition root) may reference everything.
        }
    }

    // ADR-0011 and agente-pc.md 2.1: the agent only shares the Client and the protocol Contracts with the server.
    private static string? CheckAgent(Component from, Component to)
    {
        const string Core = "DeviceCloud.Agent.Pc.Core";
        var allowed = from.Name switch
        {
            "DeviceCloud.Agent.Pc" => to.Kind is ComponentKind.Agent or ComponentKind.SharedClient or ComponentKind.SharedContracts,
            Core => to.Kind is ComponentKind.SharedClient or ComponentKind.SharedContracts,
            _ => to.Name == Core,
        };
        return allowed ? null : from.Name switch
        {
            "DeviceCloud.Agent.Pc" => "the agent must not reference server projects",
            Core => "Core may reference only DeviceCloud.Client and DeviceCloud.Contracts",
            _ => "agent adapters may reference only DeviceCloud.Agent.Pc.Core",
        };
    }

    private static string? CheckModuleLayer(Component from, Component to)
    {
        if (to.Kind is ComponentKind.Adapter or ComponentKind.Inbound or ComponentKind.Agent)
            return "modules must not depend on adapters or inbound projects";

        if (to.Kind == ComponentKind.ModuleLayer && to.Module != from.Module && to.Layer != Layer.Contracts)
            return $"module {from.Module} may reference only Contracts of module {to.Module}";

        if (to.Kind == ComponentKind.ModuleLayer && to.Module == from.Module)
        {
            return (from.Layer, to.Layer) switch
            {
                (Layer.Domain, Layer.Application or Layer.Infrastructure or Layer.Contracts) => "Domain must not depend on other layers",
                (Layer.Application, Layer.Infrastructure) => "Application must not depend on Infrastructure",
                (Layer.Contracts, Layer.Domain or Layer.Application or Layer.Infrastructure) => "Contracts must not depend on module internals",
                _ => null,
            };
        }

        // Settings rule (issue 0136, settings.md 4.3): other modules reach Settings.Contracts from Infrastructure only.
        if (to.Kind == ComponentKind.ModuleLayer && to.Module == "Settings" && from.Module != "Settings"
            && from.Layer is Layer.Domain or Layer.Application)
            return "Settings rule: Domain and Application of other modules must not reference Settings";

        return null;
    }

    public static IEnumerable<string> Violations(IEnumerable<(string From, string To)> edges)
    {
        foreach (var (f, t) in edges)
        {
            var reason = Check(Component.Parse(f), Component.Parse(t));
            if (reason is not null)
                yield return $"{f} -> {t}: {reason}";
        }
    }
}

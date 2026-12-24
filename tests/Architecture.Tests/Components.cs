using System.Text.RegularExpressions;

namespace DeviceCloud.Architecture.Tests;

public enum ComponentKind { ModuleLayer, Adapter, Inbound, Host, Agent, SharedContracts, SharedClient, Unknown }

public enum Layer { None, Domain, Application, Infrastructure, Contracts }

/// <summary>A production project (or assembly) classified by its name, following the naming conventions of docs/research/03-arquitectura-propuesta.md section 2.</summary>
public sealed record Component(string Name, ComponentKind Kind, string? Module, Layer Layer)
{
    private static readonly Regex ModuleLayerRx = new(@"^DeviceCloud\.(?<m>[A-Za-z]+)\.(?<l>Domain|Application|Infrastructure|Contracts)$");
    private static readonly Regex AdapterRx = new(@"^DeviceCloud\.Adapters\.(?<port>[A-Za-z]+)\.(?<impl>[A-Za-z0-9]+)$");

    public static Component Parse(string name)
    {
        var m = ModuleLayerRx.Match(name);
        if (m.Success)
            return new(name, ComponentKind.ModuleLayer, m.Groups["m"].Value, Enum.Parse<Layer>(m.Groups["l"].Value));

        var a = AdapterRx.Match(name);
        if (a.Success)
            return new(name, ComponentKind.Adapter, ArchitectureModel.PortModule(a.Groups["port"].Value), Layer.None);

        return name switch
        {
            "DeviceCloud.Api" or "DeviceCloud.Upload" or "DeviceCloud.Mcp" or "DeviceCloud.Jobs" => new(name, ComponentKind.Inbound, null, Layer.None),
            "DeviceCloud.Host" => new(name, ComponentKind.Host, null, Layer.None),
            // Every agent project, also one not listed yet (it then gets the strictest package list).
            _ when name == "DeviceCloud.Agent.Pc" || name.StartsWith("DeviceCloud.Agent.Pc.", StringComparison.Ordinal)
                => new(name, ComponentKind.Agent, null, Layer.None),
            "DeviceCloud.Contracts" => new(name, ComponentKind.SharedContracts, null, Layer.None),
            "DeviceCloud.Client" => new(name, ComponentKind.SharedClient, null, Layer.None),
            _ => new(name, ComponentKind.Unknown, null, Layer.None),
        };
    }
}

/// <summary>Single source of truth about the expected shape of the solution.</summary>
public static class ArchitectureModel
{
    public static readonly string[] Modules =
        ["Identity", "Authorization", "Storage", "Ingest", "Backup", "Replication", "Migration", "Approvals", "Notifications", "Audit", "Settings"];

    public static readonly string[] Layers = ["Domain", "Application", "Infrastructure", "Contracts"];

    public static readonly string[] InboundAdapters = ["DeviceCloud.Api", "DeviceCloud.Upload", "DeviceCloud.Mcp", "DeviceCloud.Jobs"];

    public static readonly string[] OutboundAdapters =
    [
        "DeviceCloud.Adapters.BlobStore.S3",
        "DeviceCloud.Adapters.BlobStore.FileSystem",
        "DeviceCloud.Adapters.Replication.S3",
        "DeviceCloud.Adapters.Replication.LocalDisk",
        "DeviceCloud.Adapters.Identity.OpenIddict",
        "DeviceCloud.Adapters.Import.Takeout",
    ];

    public static readonly string[] Agents =
    [
        "DeviceCloud.Agent.Pc",
        "DeviceCloud.Agent.Pc.Core",
        "DeviceCloud.Agent.Pc.State.Sqlite",
        "DeviceCloud.Agent.Pc.Platform.Windows",
        "DeviceCloud.Agent.Pc.Platform.Linux",
    ];

    public static readonly string[] Others =
        ["DeviceCloud.Host", "DeviceCloud.Client", "DeviceCloud.Contracts"];

    /// <summary>Assembly name of a project: the project name, except for the agent executable (agente-pc.md 2.1).</summary>
    public static string AssemblyName(string project) => project == "DeviceCloud.Agent.Pc" ? "devicecloud-agent" : project;

    /// <summary>Module whose ports an outbound adapter implements.</summary>
    public static string PortModule(string adapterPort) => adapterPort switch
    {
        "BlobStore" => "Storage",
        "Replication" => "Replication",
        "Identity" => "Identity",
        "Import" => "Migration",
        _ => adapterPort,
    };

    public static IEnumerable<string> AllExpectedProjects() =>
        Modules.SelectMany(m => Layers.Select(l => $"DeviceCloud.{m}.{l}"))
            .Concat(InboundAdapters).Concat(OutboundAdapters).Concat(Agents).Concat(Others);

    public static IEnumerable<string> AllExpectedAssemblies() => AllExpectedProjects().Select(AssemblyName);
}

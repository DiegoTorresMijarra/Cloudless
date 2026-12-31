using ArchUnitNET.Domain;
using ArchUnitNET.Domain.Dependencies;
using ArchUnitNET.Fluent;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// Type-level dependency rules (ADR-0002) built with ArchUnitNET. The same rules run against the real
/// solution and against the canary types (see <c>Canaries.cs</c>), which violate each rule on purpose.
/// </summary>
public static class TypeDependencyRules
{
    // Frameworks the Domain and Application layers must never touch.
    private const string WebFrameworks = @"^Microsoft\.AspNetCore(\.|$)";
    private const string Persistence = @"^(Microsoft\.EntityFrameworkCore|Npgsql|OpenIddict|Amazon\.S3|AWSSDK)(\.|$)";

    public sealed record NamedRule(string Name, IArchRule Rule);

    /// <param name="prefix">Regex-escaped root namespace, e.g. <c>DeviceCloud\.</c> or <c>DeviceCloud\.Canaries\.</c>.</param>
    public static IReadOnlyList<NamedRule> Build(string prefix)
    {
        var modules = string.Join("|", ArchitectureModel.Modules);
        var anyLayerOfAnyModule = $@"^{prefix}({modules})\.(Domain|Application|Infrastructure|Contracts)(\.|$)";
        var internalsOfAnyModule = $@"^{prefix}({modules})\.(Domain|Application|Infrastructure)(\.|$)";
        var inboundOrAdapterOrHost = $@"^{prefix}((Adapters|Api|Upload|Mcp|Jobs)(\.|$)|Host$)";
        var adapters = $@"^{prefix}Adapters\.";
        var inbound = $@"^{prefix}(Api|Upload|Mcp|Jobs)(\.|$)";
        var rules = new List<NamedRule>();

        void Add(string name, string subject, params string[] forbidden)
        {
            var rule = Types().That().ResideInNamespaceMatching(subject)
                .Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(string.Join("|", forbidden))
                .Because(name);
            rules.Add(new NamedRule(name, rule));
        }

        // Layer rules inside and across modules.
        Add("Domain does not depend on Application, Infrastructure or Contracts of its module",
            $@"^{prefix}({modules})\.Domain(\.|$)",
            $@"^{prefix}({modules})\.(Application|Infrastructure|Contracts)(\.|$)");
        Add("Domain does not depend on web or persistence frameworks",
            $@"^{prefix}({modules})\.Domain(\.|$)", WebFrameworks, Persistence);
        Add("Application does not depend on Infrastructure",
            $@"^{prefix}({modules})\.Application(\.|$)",
            $@"^{prefix}({modules})\.Infrastructure(\.|$)");
        Add("Application does not depend on web or persistence frameworks",
            $@"^{prefix}({modules})\.Application(\.|$)", WebFrameworks, Persistence);
        Add("Contracts do not depend on module internals",
            $@"^{prefix}({modules})\.Contracts(\.|$)", internalsOfAnyModule);
        Add("Modules do not depend on adapters, inbound projects or Host",
            anyLayerOfAnyModule, inboundOrAdapterOrHost);

        // One rule per module: only the public Contracts of other modules are reachable.
        foreach (var module in ArchitectureModel.Modules)
        {
            Add($"{module} depends only on Contracts of other modules",
                $@"^{prefix}{module}\.",
                $@"^{prefix}(?!{module}\.)({modules})\.(Domain|Application|Infrastructure)(\.|$)");
        }

        // Backup (backup.md §6): Ingest never knows Backup; Backup.Application only sees five other modules' Contracts.
        Add("Ingest does not depend on Backup",
            $@"^{prefix}Ingest\.", $@"^{prefix}Backup\.(Domain|Application|Infrastructure|Contracts)(\.|$)");
        Add("Backup.Application references only Contracts of Identity, Authorization, Storage, Ingest and Audit",
            $@"^{prefix}Backup\.(Domain|Application)(\.|$)",
            $@"^{prefix}((Replication|Migration|Notifications|Settings)\.(Domain|Application|Infrastructure|Contracts)|Approvals\.(Domain|Application|Infrastructure))(\.|$)");

        // Inbound adapters only call use cases.
        Add("Inbound adapters do not depend on Domain or Infrastructure of any module",
            inbound, internalsOfAnyModule.Replace("Domain|Application|Infrastructure", "Domain|Infrastructure"));
        Add("Inbound adapters do not depend on outbound adapters or Host", inbound, adapters, $@"^{prefix}Host$");

        // Outbound adapters: only the Application/Domain of the module whose port they implement.
        Add("Outbound adapters do not depend on inbound projects, Host or Infrastructure",
            adapters,
            $@"^{prefix}(Api|Upload|Mcp|Jobs)(\.|$)", $@"^{prefix}Host$",
            $@"^{prefix}({modules})\.Infrastructure(\.|$)");
        foreach (var (port, module) in new[] { ("BlobStore", "Storage"), ("Replication", "Replication"), ("Identity", "Identity"), ("Import", "Migration") })
        {
            Add($"Adapters.{port} depend only on the {module} module",
                $@"^{prefix}Adapters\.{port}(\.|$)",
                $@"^{prefix}(?!{module}\.)({modules})\.(Domain|Application|Infrastructure)(\.|$)");
        }

        // Shared protocol projects and the PC agent (ADR-0011).
        Add("Shared Contracts and Client do not depend on server code",
            $@"^{prefix}(Contracts|Client)(\.|$)", anyLayerOfAnyModule, inboundOrAdapterOrHost);
        Add("PC agent depends only on Client and Contracts",
            $@"^{prefix}Agent\.Pc(\.|$)", anyLayerOfAnyModule, inboundOrAdapterOrHost);

        // mcp.md 2.2: no tool reaches persistence or a blob store behind the use cases.
        const string McpNoStorage = "The MCP adapter does not use persistence, blob stores or repositories";
        rules.Add(new NamedRule(McpNoStorage, Types().That().ResideInNamespaceMatching($@"^{prefix}Mcp(\.|$)")
            .Should().NotDependOnAnyTypesThat()
            .HaveFullNameMatching(@"^Microsoft\.EntityFrameworkCore\.|\.IBlobStore$|Repository$")
            .Because(McpNoStorage)));

        AddAgentRules(prefix, rules);

        return rules;
    }

    // PC agent (agente-pc.md 2.2, issue 0186). Matching is by full type name so that single types can be named.
    private static void AddAgentRules(string prefix, List<NamedRule> rules)
    {
        var agent = $@"{prefix}Agent\.Pc\.";
        var core = $@"^{agent}Core(\.|$)";

        void Add(string name, string subject, string forbiddenTypes)
        {
            var rule = Types().That().ResideInNamespaceMatching(subject)
                .Should().NotDependOnAnyTypesThat().HaveFullNameMatching(forbiddenTypes)
                .Because(name);
            rules.Add(new NamedRule(name, rule));
        }

        const string PlatformAndState = @"Platform\.(Windows|Linux)\.|State\.Sqlite\.";
        Add("Agent Core does not depend on platform or state adapters", core,
            $@"^{agent}({PlatformAndState})|^Microsoft\.Data\.Sqlite\.|^System\.Security\.Cryptography\.(ProtectedData|DataProtectionScope)$");
        // SafeHandles is part of the portable base library.
        Add("Agent Core does not use Windows APIs", core, @"^(Microsoft\.Win32\.(?!SafeHandles\.)|Windows\.|WinRT\.)");
        // Path, the enums and the exceptions of System.IO do not touch the disk, so they are not listed.
        Add("Agent Core does not access the file system outside the adapters", core,
            @"^System\.IO\.(File|FileInfo|FileStream|FileSystemInfo|FileSystemWatcher|Directory|DirectoryInfo|DriveInfo)$");
        Add("Agent Windows adapters do not depend on Linux adapters",
            $@"^{agent}Platform\.Windows(\.|$)", $@"^{agent}Platform\.Linux\.");
        Add("Agent Linux adapters do not depend on Windows adapters",
            $@"^{agent}Platform\.Linux(\.|$)", $@"^{agent}Platform\.Windows\.");
        Add("Agent file globbing is used only by Backup.Filters",
            $@"^{agent}Core(?!\.Backup\.Filters(\.|$))(\.|$)", @"^Microsoft\.Extensions\.FileSystemGlobbing\.");

        // Member-level rule: the matcher only receives lists of names, it never walks directories (agente-pc.md 2.5).
        const string ReadsNoDirectories = "Agent file globbing never reads directories";
        rules.Add(new NamedRule(ReadsNoDirectories, Types().That().ResideInNamespaceMatching(core)
            .Should().FollowCustomCondition(
                t => !t.Dependencies.Any(ReadsDirectories), "not read directories through FileSystemGlobbing",
                "reads directories through FileSystemGlobbing")
            .Because(ReadsNoDirectories)));
    }

    private static bool ReadsDirectories(ITypeDependency dependency) =>
        dependency.Target.FullName == "Microsoft.Extensions.FileSystemGlobbing.Abstractions.DirectoryInfoWrapper"
        || dependency is MethodCallDependency call
        && call.TargetMember.FullName.Contains("Microsoft.Extensions.FileSystemGlobbing.", StringComparison.Ordinal)
        && (call.TargetMember.FullName.Contains("Matcher::Execute(", StringComparison.Ordinal)
            || call.TargetMember.FullName.Contains("::GetResultsInFullPath(", StringComparison.Ordinal));
}

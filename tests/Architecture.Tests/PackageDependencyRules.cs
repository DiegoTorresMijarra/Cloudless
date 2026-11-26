namespace DeviceCloud.Architecture.Tests;

/// <summary>
/// NuGet package rules per layer (ADR-0002, Q13, issue 0099), evaluated on the csproj XML so they have teeth
/// before any type exists. The Host (composition root) and test projects are out of scope.
///
/// HOW TO EXTEND: when an epic approves a new package, adjust the lists below in the same PR
/// (add a prefix to <see cref="ApplicationAndContractsForbidden"/> when a new infrastructure dependency is
/// approved only for Infrastructure/adapters, or add a name to <see cref="DomainWhitelist"/> if an ADR allows
/// a package in Domain). A trailing '*' means "starts with"; matching is case-insensitive. Per-project rules
/// (for example MetadataExtractor* only in DeviceCloud.Storage.Infrastructure, issue 0279) go in <see cref="Check"/>.
/// </summary>
public static class PackageDependencyRules
{
    private static readonly string[] ServerPackages =
        ["Microsoft.EntityFrameworkCore*", "Npgsql*", "Microsoft.AspNetCore.*", "OpenIddict*"];

    /// <summary>Domain: no packages nor FrameworkReference at all, except this whitelist (empty by default).</summary>
    public static readonly string[] DomainWhitelist = [];

    public static readonly string[] ApplicationAndContractsForbidden =
        [.. ServerPackages, "AWSSDK*", "ModelContextProtocol*", "Konscious.Security.Cryptography*"];

    public static readonly string[] SharedForbidden = ServerPackages;

    /// <summary>OpenTelemetry lives only in the Host (issue 0011): no module layer and no Shared project may use it.</summary>
    public static readonly string[] OpenTelemetryForbidden = ["OpenTelemetry*"];

    private const string WebSdk = "Microsoft.NET.Sdk.Web";

    public static IEnumerable<string> Check(Component component, ProjectManifest project)
    {
        if (component is { Kind: ComponentKind.ModuleLayer, Layer: Layer.Domain or Layer.Application or Layer.Contracts })
        {
            foreach (var sdk in project.Sdks.Where(s => s.StartsWith(WebSdk, StringComparison.OrdinalIgnoreCase)))
                yield return $"{project.Name}: Sdk '{sdk}' is forbidden: {component.Layer} must not use the web SDK (it brings ASP.NET Core)";
        }

        if (component.Kind is ComponentKind.ModuleLayer or ComponentKind.SharedClient or ComponentKind.SharedContracts)
        {
            foreach (var r in project.References.Where(r => Matches(r.Name, OpenTelemetryForbidden)))
                yield return $"{project.Name}: {Describe(r)}: OpenTelemetry must be referenced only by DeviceCloud.Host (composition root)";
        }

        switch (component)
        {
            case { Kind: ComponentKind.ModuleLayer, Layer: Layer.Domain }:
                foreach (var r in project.References.Where(r => !DomainWhitelist.Contains(r.Name, StringComparer.OrdinalIgnoreCase)))
                    yield return $"{project.Name}: {Describe(r)}: Domain must not reference packages or frameworks (whitelist is empty)";
                break;

            case { Kind: ComponentKind.ModuleLayer, Layer: Layer.Application or Layer.Contracts }:
                foreach (var r in project.References.Where(r => Matches(r.Name, ApplicationAndContractsForbidden)))
                    yield return $"{project.Name}: {Describe(r)}: {component.Layer} must not reference web, persistence, identity, S3, MCP or hashing packages";
                break;

            case { Kind: ComponentKind.SharedClient or ComponentKind.SharedContracts }:
                foreach (var r in project.References.Where(r => Matches(r.Name, SharedForbidden)))
                    yield return $"{project.Name}: {Describe(r)}: shared projects must not depend on server packages";
                break;
        }
    }

    public static IEnumerable<string> Violations(IEnumerable<ProjectManifest> projects) =>
        projects.SelectMany(p => Check(Component.Parse(p.Name), p));

    private static string Describe(PackageRef r) =>
        $"{(r.Kind == ReferenceKind.Framework ? "FrameworkReference" : "package")} '{r.Name}' (declared in {r.Source})";

    private static bool Matches(string name, string[] patterns) =>
        patterns.Any(p => p.EndsWith('*')
            ? name.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase)
            : name.Equals(p, StringComparison.OrdinalIgnoreCase));
}

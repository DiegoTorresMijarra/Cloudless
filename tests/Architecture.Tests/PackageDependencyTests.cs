using Xunit;

namespace DeviceCloud.Architecture.Tests;

public class PackageDependencyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pkgcanary").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Csproj(string name, string items = "", string sdk = "Microsoft.NET.Sdk", string? propsItems = null)
    {
        if (propsItems is not null)
            File.WriteAllText(Path.Combine(_root, "Directory.Build.props"), $"<Project><ItemGroup>{propsItems}</ItemGroup></Project>");
        var dir = Directory.CreateDirectory(Path.Combine(_root, "src", name)).FullName;
        var path = Path.Combine(dir, name + ".csproj");
        File.WriteAllText(path, $"<Project Sdk=\"{sdk}\"><ItemGroup>{items}</ItemGroup></Project>");
        return path;
    }

    private string[] Evaluate(string csproj) => PackageDependencyRules.Violations([ProjectManifest.Load(csproj, _root)]).ToArray();

    [Fact]
    public void Real_solution_respects_the_package_rules()
    {
        var projects = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(f => ProjectManifest.Load(f, RepoPaths.Root));
        var violations = PackageDependencyRules.Violations(projects).ToArray();
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Forbidden_package_in_Domain_fails_naming_project_package_and_rule()
    {
        var v = Evaluate(Csproj("DeviceCloud.Storage.Domain", "<PackageReference Include=\"Microsoft.EntityFrameworkCore\" />"));
        var msg = Assert.Single(v);
        Assert.Contains("DeviceCloud.Storage.Domain", msg);
        Assert.Contains("Microsoft.EntityFrameworkCore", msg);
        Assert.Contains("Domain must not reference packages", msg);
    }

    [Fact]
    public void AspNetCore_FrameworkReference_in_Application_fails()
    {
        var v = Evaluate(Csproj("DeviceCloud.Storage.Application", "<FrameworkReference Include=\"Microsoft.AspNetCore.App\" />"));
        var msg = Assert.Single(v);
        Assert.Contains("DeviceCloud.Storage.Application", msg);
        Assert.Contains("FrameworkReference 'Microsoft.AspNetCore.App'", msg);
    }

    [Fact]
    public void Web_sdk_in_Domain_fails()
    {
        var v = Evaluate(Csproj("DeviceCloud.Storage.Domain", sdk: "Microsoft.NET.Sdk.Web"));
        var msg = Assert.Single(v);
        Assert.Contains("DeviceCloud.Storage.Domain", msg);
        Assert.Contains("Domain must not use the web SDK", msg);
    }

    [Fact]
    public void Package_inherited_from_Directory_Build_props_fails_naming_the_props_file()
    {
        var v = Evaluate(Csproj("DeviceCloud.Storage.Application", propsItems: "<PackageReference Include=\"Npgsql\" />"));
        var msg = Assert.Single(v);
        Assert.Contains("DeviceCloud.Storage.Application", msg);
        Assert.Contains("Npgsql", msg);
        Assert.Contains("Directory.Build.props", msg);
    }

    [Fact]
    public void Server_package_in_Shared_fails()
    {
        var v = Evaluate(Csproj("DeviceCloud.Contracts", "<PackageReference Include=\"Npgsql\" />"));
        var msg = Assert.Single(v);
        Assert.Contains("DeviceCloud.Contracts", msg);
        Assert.Contains("shared projects must not depend on server packages", msg);
    }

    [Theory]
    [InlineData("DeviceCloud.Storage.Contracts", "AWSSDK.S3")]
    [InlineData("DeviceCloud.Storage.Application", "OpenIddict.Abstractions")]
    [InlineData("DeviceCloud.Storage.Application", "ModelContextProtocol")]
    [InlineData("DeviceCloud.Storage.Application", "Konscious.Security.Cryptography.Argon2")]
    [InlineData("DeviceCloud.Client", "Microsoft.EntityFrameworkCore.Relational")]
    public void Other_forbidden_packages_fail(string project, string package) =>
        Assert.Single(Evaluate(Csproj(project, $"<PackageReference Include=\"{package}\" />")));

    [Theory]
    [InlineData("DeviceCloud.Storage.Domain")]
    [InlineData("DeviceCloud.Storage.Application")]
    [InlineData("DeviceCloud.Storage.Contracts")]
    [InlineData("DeviceCloud.Storage.Infrastructure")]
    [InlineData("DeviceCloud.Client")]
    [InlineData("DeviceCloud.Contracts")]
    public void OpenTelemetry_outside_the_Host_fails(string project)
    {
        var v = Evaluate(Csproj(project, "<PackageReference Include=\"OpenTelemetry.Extensions.Hosting\" />"));
        Assert.Contains(v, m => m.Contains("OpenTelemetry must be referenced only by DeviceCloud.Host"));
    }

    [Theory]
    [InlineData("DeviceCloud.Storage.Infrastructure", "Npgsql.EntityFrameworkCore.PostgreSQL")]
    [InlineData("DeviceCloud.Storage.Application", "Microsoft.Extensions.Logging.Abstractions")]
    [InlineData("DeviceCloud.Client", "Microsoft.Extensions.Http")]
    [InlineData("DeviceCloud.Host", "OpenTelemetry.Exporter.Prometheus.AspNetCore")]
    public void Allowed_references_pass(string project, string package) =>
        Assert.Empty(Evaluate(Csproj(project, $"<PackageReference Include=\"{package}\" />")));

    [Fact]
    public void Host_with_web_sdk_is_not_restricted() =>
        Assert.Empty(Evaluate(Csproj("DeviceCloud.Host", sdk: "Microsoft.NET.Sdk.Web")));

    // Issue 0279: escenario "la biblioteca fuera de su proyecto".
    [Theory]
    [InlineData("DeviceCloud.Storage.Application", "MetadataExtractor")]
    [InlineData("DeviceCloud.Storage.Application", "XmpCore")]
    [InlineData("DeviceCloud.Backup.Infrastructure", "MetadataExtractor")]
    [InlineData("DeviceCloud.Host", "MetadataExtractor")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "XmpCore")]
    [InlineData("DeviceCloud.Mcp", "XmpCore")]
    public void The_EXIF_library_outside_Storage_Infrastructure_fails(string project, string package)
    {
        var v = Evaluate(Csproj(project, $"<PackageReference Include=\"{package}\" />"));

        Assert.Contains(v, m => m.Contains(project) && m.Contains(package) && m.Contains("only in DeviceCloud.Storage.Infrastructure"));
    }

    [Fact]
    public void The_EXIF_library_in_Storage_Infrastructure_is_allowed() =>
        Assert.Empty(Evaluate(Csproj("DeviceCloud.Storage.Infrastructure",
            "<PackageReference Include=\"MetadataExtractor\" /><PackageReference Include=\"XmpCore\" />")));
}

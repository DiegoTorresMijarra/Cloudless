using System.Xml.Linq;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0186: packages allowed per agent project and in DeviceCloud.Client (agente-pc.md 2.5, Q94).</summary>
public class AgentRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("agentpkg").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string[] Evaluate(string project, string item)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, project)).FullName;
        var path = Path.Combine(dir, project + ".csproj");
        File.WriteAllText(path, $"<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>{item}</ItemGroup></Project>");
        return PackageDependencyRules.Violations([ProjectManifest.Load(path, _root)]).ToArray();
    }

    [Theory]
    [InlineData("DeviceCloud.Agent.Pc", "Serilog")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "System.CommandLine")]
    [InlineData("DeviceCloud.Agent.Pc", "Microsoft.Extensions.Hosting.WindowsServices")]
    [InlineData("DeviceCloud.Agent.Pc", "Microsoft.Extensions.FileSystemGlobbing")]
    [InlineData("DeviceCloud.Agent.Pc", "Microsoft.Data.Sqlite")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "Microsoft.Data.Sqlite")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "System.Security.Cryptography.ProtectedData")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "Microsoft.Extensions.Hosting")]
    [InlineData("DeviceCloud.Agent.Pc.State.Sqlite", "System.Security.Cryptography.ProtectedData")]
    [InlineData("DeviceCloud.Agent.Pc.Platform.Windows", "Microsoft.Data.Sqlite")]
    [InlineData("DeviceCloud.Agent.Pc.Platform.Linux", "Tmds.DBus")]
    [InlineData("DeviceCloud.Agent.Pc.Unlisted", "Microsoft.Extensions.Logging.Abstractions")]
    public void Unapproved_package_in_the_agent_fails_naming_project_and_package(string project, string package)
    {
        var message = Assert.Single(Evaluate(project, $"<PackageReference Include=\"{package}\" />"));
        Assert.Contains(project, message);
        Assert.Contains($"'{package}'", message);
    }

    [Theory]
    [InlineData("DeviceCloud.Agent.Pc", "Microsoft.Extensions.Hosting")]
    [InlineData("DeviceCloud.Agent.Pc", "Microsoft.Extensions.Hosting.Systemd")]
    [InlineData("DeviceCloud.Agent.Pc", "System.CommandLine")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "Microsoft.Extensions.FileSystemGlobbing")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "Microsoft.Extensions.Logging.Abstractions")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "Microsoft.Extensions.Configuration.Abstractions")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "Microsoft.Extensions.DependencyInjection.Abstractions")]
    [InlineData("DeviceCloud.Agent.Pc.Core", "Microsoft.Extensions.Options")]
    [InlineData("DeviceCloud.Agent.Pc.State.Sqlite", "Microsoft.Data.Sqlite")]
    [InlineData("DeviceCloud.Agent.Pc.Platform.Windows", "System.Security.Cryptography.ProtectedData")]
    public void Approved_package_in_its_agent_project_passes(string project, string package) =>
        Assert.Empty(Evaluate(project, $"<PackageReference Include=\"{package}\" />"));

    [Theory]
    [InlineData("<PackageReference Include=\"Newtonsoft.Json\" />", "Newtonsoft.Json")]
    [InlineData("<PackageReference Include=\"System.CommandLine\" />", "System.CommandLine")]
    [InlineData("<PackageReference Include=\"Microsoft.Extensions.FileSystemGlobbing\" />", "Microsoft.Extensions.FileSystemGlobbing")]
    [InlineData("<FrameworkReference Include=\"Microsoft.WindowsDesktop.App\" />", "Microsoft.WindowsDesktop.App")]
    public void Package_outside_dotnet_in_the_client_fails(string item, string name)
    {
        var violations = Evaluate("DeviceCloud.Client", item);
        Assert.Contains(violations, m => m.Contains($"'{name}'") && m.Contains("DeviceCloud.Client must not"));
    }

    [Fact]
    public void Agent_projects_do_not_reference_the_Windows_service_package()
    {
        var files = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src", "Agents"), "*.csproj", SearchOption.AllDirectories).ToArray();
        Assert.Equal(ArchitectureModel.Agents.Order(), files.Select(f => Path.GetFileNameWithoutExtension(f)).Order());
        Assert.DoesNotContain(
            files.SelectMany(f => ProjectManifest.Load(f, RepoPaths.Root).References),
            r => r.Name == "Microsoft.Extensions.Hosting.WindowsServices");
    }

    [Fact]
    public void Agent_executable_is_named_devicecloud_agent()
    {
        var csproj = Path.Combine(RepoPaths.Root, "src", "Agents", "DeviceCloud.Agent.Pc", "DeviceCloud.Agent.Pc.csproj");
        Assert.Equal("devicecloud-agent", Assert.Single(XDocument.Load(csproj).Descendants("AssemblyName")).Value);
    }
}

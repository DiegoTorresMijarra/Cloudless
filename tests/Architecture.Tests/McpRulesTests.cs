using DeviceCloud.Mcp;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;
using Xunit;

namespace DeviceCloud.Architecture.Tests;

/// <summary>Issue 0264: the rules of mcp.md 2.2.</summary>
public class McpRulesTests
{
    [Fact]
    public void The_tool_classes_of_the_adapter_only_receive_use_cases()
    {
        var tools = typeof(McpAdapter).Assembly.GetTypes()
            .Where(t => t.IsDefined(typeof(McpServerToolTypeAttribute), false)).ToArray();

        Assert.Equal(5, tools.Length); // StorageTools, ContentTools, BackupTools, ApprovalTools, AdminTools
        Assert.Empty(McpToolRules.Violations(tools));
    }

    [Fact]
    public void A_tool_class_that_takes_infrastructure_in_its_constructor_is_reported_by_name()
    {
        var violations = McpToolRules.Violations([typeof(FixtureToolWithDbContext), typeof(FixtureAllowedTool)]).ToArray();

        var violation = Assert.Single(violations);
        Assert.Contains(nameof(FixtureToolWithDbContext), violation);
        Assert.Contains(nameof(DbContext), violation);
    }

    [Theory]
    [InlineData("DeviceCloud.Storage.Application", "ModelContextProtocol")]
    [InlineData("DeviceCloud.Storage.Infrastructure", "ModelContextProtocol")]
    [InlineData("DeviceCloud.Backup.Infrastructure", "ModelContextProtocol.Core")]
    public void A_module_that_references_the_MCP_SDK_is_rejected(string project, string package)
    {
        var manifest = new ProjectManifest(project, [], [new PackageRef(ReferenceKind.Package, package, project + ".csproj")]);

        Assert.Contains(PackageDependencyRules.Violations([manifest]), v => v.Contains(package, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("DeviceCloud.Contracts")]
    [InlineData("DeviceCloud.Storage.Infrastructure")]
    [InlineData("DeviceCloud.Storage.Domain")]
    public void The_adapter_may_not_reference_shared_contracts_nor_module_internals(string target) =>
        Assert.NotEmpty(ProjectDependencyRules.Violations([("DeviceCloud.Mcp", target)]));

    [McpServerToolType]
    private sealed class FixtureToolWithDbContext(DbContext db)
    {
        public object Db => db;
    }

    [McpServerToolType]
    private sealed class FixtureAllowedTool(DeviceCloud.Storage.Application.Nodes.NodeUseCases nodes)
    {
        public object Nodes => nodes;
    }
}

using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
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

    [Fact]
    public void The_tools_that_never_execute_only_ask_the_approvals_facade()
    {
        var tools = typeof(McpAdapter).Assembly.GetTypes()
            .Where(t => t.IsDefined(typeof(McpServerToolTypeAttribute), false));

        Assert.Empty(McpToolRules.ApprovalViolations(tools));
    }

    [Theory]
    [InlineData(typeof(FixtureApprovalOnlyThatSetsTheAce), "fixture_set_acl")]
    [InlineData(typeof(FixtureApprovalOnlyThroughAHelper), "fixture_helper")]
    [InlineData(typeof(FixtureApprovalOnlyThatNeverAsks), "fixture_silent")]
    [InlineData(typeof(FixtureListedToolWithoutTheMark), "set_acl")]
    public void A_tool_that_never_executes_and_does_something_else_is_reported_by_name(Type fixture, string tool)
    {
        var violations = McpToolRules.ApprovalViolations([fixture]).ToArray();

        Assert.NotEmpty(violations);
        Assert.All(violations, v => Assert.StartsWith(tool + ":", v));
    }

    [McpServerToolType]
    private sealed class FixtureApprovalOnlyThatSetsTheAce
    {
        [McpServerTool(Name = "fixture_set_acl"), ApprovalOnly]
        public async Task<object> Run(RequestContext<CallToolRequestParams> context, CancellationToken ct)
        {
            await context.Services!.GetRequiredService<IApprovalsFacade>().RequestAsync(null!, "x", default, null, ct);
            return await context.Services!.GetRequiredService<AclService>()
                .SetAceAsync(null!, Guid.Empty, "user", Guid.Empty, [], [], ct);
        }
    }

    [McpServerToolType]
    private sealed class FixtureApprovalOnlyThroughAHelper
    {
        [McpServerTool(Name = "fixture_helper"), ApprovalOnly]
        public Task<object> Run(RequestContext<CallToolRequestParams> context, CancellationToken ct)
        {
            Func<Task<object>> later = async () =>
            {
                await context.Services!.GetRequiredService<IApprovalsFacade>().RequestAsync(null!, "x", default, null, ct);
                await RemoveAsync(context.Services!, ct);
                return "";
            };
            return later();
        }

        private static async Task RemoveAsync(IServiceProvider services, CancellationToken ct) =>
            await services.GetRequiredService<AclService>().RemoveAceAsync(null!, Guid.Empty, "user", Guid.Empty, ct);
    }

    [McpServerToolType]
    private sealed class FixtureApprovalOnlyThatNeverAsks
    {
        [McpServerTool(Name = "fixture_silent"), ApprovalOnly]
        public string Run() => "done";
    }

    [McpServerToolType]
    private sealed class FixtureListedToolWithoutTheMark
    {
        [McpServerTool(Name = "set_acl")]
        public async Task Run(RequestContext<CallToolRequestParams> context, CancellationToken ct) =>
            await context.Services!.GetRequiredService<IApprovalsFacade>().RequestAsync(null!, "x", default, null, ct);
    }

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

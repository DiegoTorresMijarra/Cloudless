using System.Reflection;
using DeviceCloud.Mcp;
using ModelContextProtocol.Server;
using Xunit;

namespace DeviceCloud.Unit.Tests.Mcp;

public sealed class McpToolCostsTests
{
    [Fact]
    public void Every_tool_of_the_catalog_has_a_cost_class()
    {
        var tools = typeof(McpAdapter).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .ToList();

        Assert.NotEmpty(tools);
        Assert.DoesNotContain(tools, name => !McpToolCosts.All.ContainsKey(name));
    }

    [Theory]
    [InlineData("search_files")]
    [InlineData("read_text")]
    [InlineData("get_metadata")]
    [InlineData("write_file")]
    [InlineData("run_export")] // E10
    [InlineData("run_replica")] // E11
    public void The_heavy_tools_are_expensive(string tool) =>
        Assert.Equal(McpToolCost.Expensive, McpToolCosts.All.GetValueOrDefault(tool));
}

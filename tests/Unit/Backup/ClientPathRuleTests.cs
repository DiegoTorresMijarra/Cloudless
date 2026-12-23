using System.Text.Json;
using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0148 (backup.md 14.3), domain layer. The table is shared with the PWA: <c>tests/TestData/client-path-cases.json</c>.</summary>
public sealed class ClientPathRuleTests
{
    private sealed record Case(string Platform, string Path, string Result, string? Reason);

    private static List<Case> Table()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DeviceCloud.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var json = File.ReadAllText(Path.Combine(root.FullName, "tests", "TestData", "client-path-cases.json"));
        return JsonSerializer.Deserialize<List<Case>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    [Fact]
    public void Every_case_of_the_shared_table_gets_its_result_and_reason()
    {
        var table = Table();
        Assert.NotEmpty(table);

        var wrong = new List<string>();
        foreach (var c in table)
        {
            Assert.Contains(c.Result, new[] { "valid", "invalid" });
            Assert.Equal(c.Result == "valid", c.Reason is null);
            var actual = ClientPathRule.Check(c.Path, Enum.Parse<ClientPathPlatform>(c.Platform), 1024);
            if (actual != c.Reason) wrong.Add($"{c.Platform} {JsonSerializer.Serialize(c.Path)}: expected {c.Reason ?? "valid"}, got {actual ?? "valid"}");
        }
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void The_maximum_length_is_the_configured_one()
    {
        Assert.Null(ClientPathRule.Check("/" + new string('a', 255), ClientPathPlatform.Linux, 256));
        Assert.Equal(ClientPathReasons.InvalidFormat, ClientPathRule.Check("/" + new string('a', 256), ClientPathPlatform.Linux, 256));
    }
}

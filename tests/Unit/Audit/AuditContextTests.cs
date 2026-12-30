using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Audit;

/// <summary>Issue 0267: the closed list of IAuditContext, and the two keys of mcp.tool.called that look like secrets.</summary>
public sealed class AuditContextTests
{
    private static readonly Dictionary<string, string> CallDetails = new() { ["code"] = "node_action_denied", ["tokenId"] = "x" };

    [Fact]
    public void A_key_out_of_the_list_is_refused() =>
        Assert.Throws<ArgumentException>(() => new AuditContext().Set("password", "x"));

    [Fact]
    public void The_entry_of_a_tool_call_may_carry_its_error_code_and_its_token_id() =>
        AuditDetailsSanitizer.EnsureNoSecrets(CallDetails, "mcp.tool.called");

    [Theory]
    [InlineData("storage.node.created", "code")]
    [InlineData("storage.node.created", "tokenId")]
    [InlineData("mcp.tool.called", "token")]
    [InlineData("mcp.tool.called", "password")]
    public void No_other_action_or_key_is_let_through(string action, string key) =>
        Assert.Throws<InvalidAuditRecordException>(() =>
            AuditDetailsSanitizer.EnsureNoSecrets(new Dictionary<string, string> { [key] = "x" }, action));
}

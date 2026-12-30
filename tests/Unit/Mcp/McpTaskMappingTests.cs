using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Mcp;
using ModelContextProtocol.Extensions.Tasks;
using Xunit;

#pragma warning disable MCPEXP001, MCPEXP002

namespace DeviceCloud.Unit.Tests.Mcp;

/// <summary>Issue 0307: the state of a request seen as the state of its task.</summary>
public sealed class McpTaskMappingTests
{
    private const string Url = "https://nube.example/approvals/1";
    private static readonly DateTimeOffset Created = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Decided = Created.AddMinutes(3);
    private static readonly Guid Id = Guid.NewGuid();

    private static GetTaskResult Map(string status, string? result = null, string? failureCode = null, bool decided = true) =>
        McpTaskMapping.ToTask(new RequesterApproval(Id, "nodes.trash", status, Created, Created.AddDays(1), decided ? Decided : null,
            result is null ? null : JsonDocument.Parse(result).RootElement, failureCode, DeliveredAsTask: true),
            Url, TimeSpan.FromDays(30), TimeSpan.FromSeconds(10));

    private static void AssertCommon(GetTaskResult task, DateTimeOffset updated)
    {
        Assert.Equal(Id.ToString(), task.TaskId);
        Assert.Equal(Created, task.CreatedAt);
        Assert.Equal(updated, task.LastUpdatedAt);
        Assert.Equal(TimeSpan.FromDays(30), task.TimeToLive);
        Assert.Equal(10_000, task.PollIntervalMs);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("executing")]
    public void A_request_not_finished_is_working_and_says_where_to_approve_it(string status)
    {
        var task = Assert.IsType<WorkingTaskResult>(Map(status, decided: false));

        AssertCommon(task, Created);
        Assert.Contains("aprobación", task.StatusMessage);
        Assert.Equal(Url, task.Meta!["approvalUrl"]!.GetValue<string>());
    }

    [Fact]
    public void A_succeeded_request_is_completed_with_the_result_of_get_approval()
    {
        var task = Assert.IsType<CompletedTaskResult>(Map("succeeded", """{"name":"2024"}"""));

        AssertCommon(task, Decided);
        Assert.False(task.Result.TryGetProperty("isError", out var error) && error.GetBoolean());
        var content = task.Result.GetProperty("structuredContent");
        Assert.Equal("succeeded", content.GetProperty("status").GetString());
        Assert.Equal("2024", content.GetProperty("result").GetProperty("name").GetString());
        Assert.Contains("$.result.name", task.Result.GetProperty("_meta").GetRawText());
    }

    [Theory]
    [InlineData("failed", "approval_target_changed", "execution_failed")]
    [InlineData("interrupted", null, "approval_interrupted")]
    [InlineData("rejected", null, "approval_rejected")]
    [InlineData("expired", null, "approval_expired")]
    public void A_request_that_did_not_succeed_is_completed_with_an_error(string status, string? failureCode, string code)
    {
        var task = Assert.IsType<CompletedTaskResult>(Map(status, failureCode: failureCode));

        AssertCommon(task, Decided);
        Assert.True(task.Result.GetProperty("isError").GetBoolean());
        var content = task.Result.GetProperty("structuredContent");
        Assert.Equal(code, content.GetProperty("code").GetString());
        if (failureCode is null)
            Assert.False(content.TryGetProperty("details", out _), content.GetRawText());
        else
            Assert.Equal(failureCode, content.GetProperty("details").GetProperty("failureCode").GetString());
    }

    [Fact]
    public void A_cancelled_request_is_a_cancelled_task() =>
        AssertCommon(Assert.IsType<CancelledTaskResult>(Map("cancelled")), Decided);
}

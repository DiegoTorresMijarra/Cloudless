using System.Text.Json.Nodes;
using S2.McpServer.Mcp;

namespace S2.Spike.Tests;

/// <summary>approvals.md 6.6: signed, bound to credential, tool and parameters, expiring and of one use.</summary>
public sealed class ConfirmationTokenTests : IDisposable
{
    private const string Scopes = "dc.mcp dc.delete";

    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task UsedRequestStateIsRejected()
    {
        var token = await server.AccessTokenAsync(Scopes);
        var state = await StateAsync(server, token, "node-2");
        var first = await server.DeleteAsync(token, "node-2", requestState: state, answer: SpikeServer.Accept(true),
            capabilities: SpikeServer.Elicitation());
        Assert.Equal("deleted", (string?)SpikeServer.ToolJson(first)["status"]);

        var second = await server.DeleteAsync(token, "node-2", requestState: state, answer: SpikeServer.Accept(true),
            capabilities: SpikeServer.Elicitation());

        AssertRejected(second, "replayed");
        Assert.Equal(["node-2"], server.Nodes.Deletions);
    }

    [Theory]
    [InlineData("expired", "expired")]
    [InlineData("other parameters", "params_changed")]
    [InlineData("tampered", "bad_signature")]
    [InlineData("other credential", "other_credential")]
    public async Task InvalidRequestStateDeletesNothing(string fault, string reason)
    {
        var token = await server.AccessTokenAsync(Scopes);
        var state = await StateAsync(server, token, "node-2");
        var node = "node-2";
        switch (fault)
        {
            case "expired":
                server.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
                break;
            case "other parameters":
                node = "node-3";
                break;
            case "tampered":
                state = (state[0] == 'A' ? "B" : "A") + state[1..];
                break;
            default:
                token = await server.AccessTokenAsync(Scopes);
                break;
        }

        var message = await server.DeleteAsync(token, node, requestState: state, answer: SpikeServer.Accept(true),
            capabilities: SpikeServer.Elicitation());

        AssertRejected(message, reason);
        Assert.Empty(server.Nodes.Deletions);
    }

    [Theory]
    [InlineData("used", "replayed")]
    [InlineData("expired", "expired")]
    [InlineData("other parameters", "params_changed")]
    public async Task InvalidConfirmationTokenOfAnApprovalDeletesNothing(string fault, string reason)
    {
        var token = await server.AccessTokenAsync(Scopes);
        var request = SpikeServer.ToolJson(await server.DeleteAsync(token, "node-2"));
        var confirmation = (string)request["confirmationToken"]!;
        await server.DecideAsync((string)request["approvalId"]!, "approve");
        var node = "node-2";
        switch (fault)
        {
            case "used":
                await server.DeleteAsync(token, node, confirmation);
                break;
            case "expired":
                server.Clock.Advance(Approval.Lifetime + TimeSpan.FromSeconds(1));
                break;
            default:
                node = "node-3";
                break;
        }

        var message = await server.DeleteAsync(token, node, confirmation);

        AssertRejected(message, reason);
        Assert.Equal(fault == "used" ? ["node-2"] : [], server.Nodes.Deletions);
    }

    [Fact]
    public async Task RequestStateIsNotAnApprovalAndAnApprovalTokenIsNotAnAnswer()
    {
        var token = await server.AccessTokenAsync(Scopes);
        var state = await StateAsync(server, token, "node-2");
        var request = SpikeServer.ToolJson(await server.DeleteAsync(token, "node-3"));

        var stateAsArgument = await server.DeleteAsync(token, "node-2", confirmationToken: state);
        var approvalAsState = await server.DeleteAsync(token, "node-3",
            requestState: (string)request["confirmationToken"]!, answer: SpikeServer.Accept(true),
            capabilities: SpikeServer.Elicitation());

        AssertRejected(stateAsArgument, "wrong_layer");
        AssertRejected(approvalAsState, "wrong_layer");
        Assert.Empty(server.Nodes.Deletions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoSimultaneousRedemptionsDeleteOnce(bool outOfBand)
    {
        var gate = new BarrierGate(2);
        using var racing = new SpikeServer { Gate = gate };
        var token = await racing.AccessTokenAsync(Scopes);
        Func<Task<JsonNode>> redeem;
        if (outOfBand)
        {
            var request = SpikeServer.ToolJson(await racing.DeleteAsync(token, "node-2"));
            await racing.DecideAsync((string)request["approvalId"]!, "approve");
            redeem = () => racing.DeleteAsync(token, "node-2", (string)request["confirmationToken"]!);
        }
        else
        {
            var state = await StateAsync(racing, token, "node-2");
            redeem = () => racing.DeleteAsync(token, "node-2", requestState: state, answer: SpikeServer.Accept(true),
                capabilities: SpikeServer.Elicitation());
        }

        var answers = (await Task.WhenAll(redeem(), redeem())).Select(SpikeServer.ToolJson).ToArray();

        Assert.Equal(2, gate.Arrived);
        Assert.Single(answers, answer => (string?)answer["status"] == "deleted");
        Assert.Single(answers, answer => (string?)answer["reason"] == "replayed");
        Assert.Equal(["node-2"], racing.Nodes.Deletions);
    }

    private static async Task<string> StateAsync(SpikeServer target, string token, string nodeId)
    {
        var message = await target.DeleteAsync(token, nodeId, capabilities: SpikeServer.Elicitation());
        var state = (string?)message["result"]?["requestState"];
        Assert.True(state is not null, $"no input_required: {message.ToJsonString()}");
        return state;
    }

    private void AssertRejected(JsonNode message, string reason)
    {
        var body = SpikeServer.ToolJson(message);
        Assert.Equal("confirmation_invalid", (string?)body["code"]);
        Assert.Equal(reason, (string?)body["reason"]);
        Assert.True((bool?)message["result"]!["isError"]);
        Assert.Contains(server.Log, line =>
            line.Contains("mcp.confirmation.rejected") && line.Contains("reason=" + reason));
    }

    /// <summary>Nobody consumes until the expected number of redemptions have passed every check.</summary>
    private sealed class BarrierGate(int participants) : IRedemptionGate
    {
        private readonly TaskCompletionSource open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int arrived;

        public int Arrived => arrived;

        public Task WaitAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref arrived) == participants)
            {
                open.SetResult();
            }

            return open.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
    }
}

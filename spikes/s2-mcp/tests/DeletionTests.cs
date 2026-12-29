using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using S2.McpServer.Mcp;

namespace S2.Spike.Tests;

/// <summary>Gherkin scenarios of issue 0004: the two layers of the confirmation of delete_node.</summary>
public sealed class DeletionTests : IDisposable
{
    private const string Scopes = "dc.mcp dc.delete";

    private readonly SpikeServer server = new();

    public void Dispose() => server.Dispose();

    [Fact]
    public async Task MrtrClientConfirmsAndTheNodeIsDeletedOnce()
    {
        var questions = new List<string>();
        var token = await server.AccessTokenAsync(Scopes);
        await using var client = await server.McpClientAsync(token, question =>
        {
            questions.Add(question!.Message);
            return Answer("accept", confirm: true);
        });

        var tool = Assert.Single(await client.ListToolsAsync(), t => t.Name == "delete_node");
        Assert.True(tool.ProtocolTool.Annotations?.DestructiveHint);
        var result = await client.CallToolAsync("delete_node", new Dictionary<string, object?> { ["nodeId"] = "node-2" });

        Assert.Equal("deleted", (string?)Json(result)["status"]);
        Assert.Equal(["node-2"], server.Nodes.Deletions);
        Assert.Equal(
            "Enviar a la papelera la carpeta «Fotos» de «Espacio familiar» (contiene 1234 ficheros).",
            Assert.Single(questions));
    }

    [Fact]
    public async Task InputRequiredCarriesTheElicitationAndTheRequestState()
    {
        var token = await server.AccessTokenAsync(Scopes);

        var message = await server.DeleteAsync(token, "node-3", capabilities: SpikeServer.Elicitation());

        var result = message["result"]!;
        Assert.Equal("input_required", (string?)result["resultType"]);
        Assert.False(string.IsNullOrEmpty((string?)result["requestState"]));
        var request = result["inputRequests"]!["confirm"]!;
        Assert.Equal("elicitation/create", (string?)request["method"]);
        Assert.Equal("boolean", (string?)request["params"]!["requestedSchema"]!["properties"]!["confirm"]!["type"]);
        Assert.Empty(server.Nodes.Deletions);
    }

    [Theory]
    [InlineData("decline", null)]
    [InlineData("cancel", null)]
    [InlineData("accept", false)]
    public async Task DecliningCancellingOrAnsweringNoDeletesNothing(string action, bool? confirm)
    {
        var token = await server.AccessTokenAsync(Scopes);
        await using var client = await server.McpClientAsync(token, _ => Answer(action, confirm));

        var result = await client.CallToolAsync("delete_node", new Dictionary<string, object?> { ["nodeId"] = "node-3" });

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("cancelled_by_user", (string?)Json(result)["status"]);
        Assert.Empty(server.Nodes.Deletions);
        Assert.Empty(server.Approvals.All);
    }

    [Fact]
    public async Task ClientWithoutMrtrGetsAnApprovalRequestAndRepeatsAfterTheApproval()
    {
        var token = await server.AccessTokenAsync(Scopes);
        await using var client = await server.McpClientAsync(token);
        var arguments = new Dictionary<string, object?> { ["nodeId"] = "node-2" };

        var first = Json(await client.CallToolAsync("delete_node", arguments));
        var approvalId = (string)first["approvalId"]!;
        var confirmation = (string)first["confirmationToken"]!;

        Assert.Equal("approval_required", (string?)first["status"]);
        Assert.Equal($"{SpikeServer.BaseUrl}/approvals/{approvalId}", (string?)first["approvalUrl"]);
        Assert.Equal(
            "Esta acción necesita la aprobación de su dueño en Device Cloud. Pídele que la revise en la bandeja de aprobaciones.",
            (string?)first["message"]);
        arguments["confirmationToken"] = confirmation;
        // Not approved yet: the token is worthless and is not burnt.
        var early = Json(await client.CallToolAsync("delete_node", arguments));
        Assert.Equal("approval_required", (string?)early["status"]);
        Assert.Equal(approvalId, (string?)early["approvalId"]);
        Assert.Empty(server.Nodes.Deletions);

        Assert.Equal(HttpStatusCode.OK, await server.DecideAsync(approvalId, "approve"));
        var second = Json(await client.CallToolAsync("delete_node", arguments));

        Assert.Equal("deleted", (string?)second["status"]);
        Assert.Equal(["node-2"], server.Nodes.Deletions);
        Assert.Equal(ApprovalState.Executed, Assert.Single(server.Approvals.All).State);
    }

    [Fact]
    public async Task RepeatingWithoutApprovalReusesThePendingRequest()
    {
        var token = await server.AccessTokenAsync(Scopes);

        var first = SpikeServer.ToolJson(await server.DeleteAsync(token, "node-2"));
        var second = SpikeServer.ToolJson(await server.DeleteAsync(token, "node-2"));
        var other = SpikeServer.ToolJson(await server.DeleteAsync(token, "node-3"));

        Assert.Equal((string?)first["approvalId"], (string?)second["approvalId"]);
        Assert.NotEqual((string?)first["approvalId"], (string?)other["approvalId"]);
        Assert.Equal(2, server.Approvals.All.Count);
    }

    [Fact]
    public async Task RejectedRequestDeletesNothingAndOnlyTheOwnerOfThePasswordDecides()
    {
        var token = await server.AccessTokenAsync(Scopes);
        var first = SpikeServer.ToolJson(await server.DeleteAsync(token, "node-2"));
        var approvalId = (string)first["approvalId"]!;

        Assert.Equal(HttpStatusCode.Unauthorized, await server.DecideAsync(approvalId, "approve", password: "nope"));
        Assert.Equal(HttpStatusCode.OK, await server.DecideAsync(approvalId, "reject"));
        Assert.Equal(HttpStatusCode.Conflict, await server.DecideAsync(approvalId, "approve"));
        var second = SpikeServer.ToolJson(
            await server.DeleteAsync(token, "node-2", (string)first["confirmationToken"]!));

        Assert.Equal("cancelled_by_user", (string?)second["status"]);
        Assert.Empty(server.Nodes.Deletions);
    }

    [Fact]
    public async Task OutOfBandApprovalCanBeForcedOnAClientWithMrtr()
    {
        using var strict = new SpikeServer { RequireOutOfBandApproval = true };
        var token = await strict.AccessTokenAsync(Scopes);
        await using var client = await strict.McpClientAsync(token, _ => throw new InvalidOperationException("asked"));

        var result = Json(await client.CallToolAsync("delete_node", new Dictionary<string, object?> { ["nodeId"] = "node-2" }));

        Assert.Equal("approval_required", (string?)result["status"]);
        Assert.Empty(strict.Nodes.Deletions);
    }

    [Fact]
    public async Task TokenWithoutDeleteScopeIsRejectedBeforeAnyRequestExists()
    {
        var token = await server.AccessTokenAsync("dc.mcp");
        await using var client = await server.McpClientAsync(token, _ => throw new InvalidOperationException("asked"));

        Assert.DoesNotContain(await client.ListToolsAsync(), t => t.Name == "delete_node");
        var failure = await Assert.ThrowsAsync<McpProtocolException>(async () =>
            await client.CallToolAsync("delete_node", new Dictionary<string, object?> { ["nodeId"] = "node-2" }));
        var raw = await server.DeleteAsync(token, "node-2");

        Assert.Contains("requires authorization", failure.Message);
        Assert.NotNull(raw["error"]);
        Assert.Empty(server.Approvals.All);
        Assert.Empty(server.Nodes.Deletions);
    }

    [Fact]
    public async Task TheConsentScreenCanWithholdTheDeletePermission()
    {
        var client = await server.RegisterAsync("public", "https://app.example/callback");
        var verifier = SpikeServer.Base64Url(new byte[32]);
        var challenge = SpikeServer.Base64Url(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.ASCII.GetBytes(verifier)));
        var parameters = SpikeServer.AuthorizationParameters(client, challenge, Scopes, SpikeServer.Resource);
        parameters["deny_delete"] = "on";

        using var response = await server.AuthorizeAsync(parameters);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var (_, body) = await server.TokenAsync(SpikeServer.CodeExchange(
            client, SpikeServer.Query(response.Headers.Location!)["code"], verifier));

        var access = (string)body["access_token"]!;
        Assert.Equal("dc.mcp", (string?)SpikeServer.JwtPayload(access)["scope"]);
    }

    [Fact]
    public async Task TheApprovalUrlServesAPageWhereTheOwnerDecides()
    {
        var token = await server.AccessTokenAsync(Scopes);
        var request = SpikeServer.ToolJson(await server.DeleteAsync(token, "node-2"));
        var path = new Uri((string)request["approvalUrl"]!).AbsolutePath;

        using var page = await server.Http().GetAsync(path);
        var shown = await page.Content.ReadAsStringAsync();
        using var wrong = await server.Http().PostAsync(path, Decision("nope"));
        using var right = await server.Http().PostAsync(path, Decision(server.Password));
        var deleted = SpikeServer.ToolJson(
            await server.DeleteAsync(token, "node-2", (string)request["confirmationToken"]!));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("contiene 1234 ficheros", WebUtility.HtmlDecode(shown));
        Assert.DoesNotContain((string)request["confirmationToken"]!, shown);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal("deleted", (string?)deleted["status"]);

        static FormUrlEncodedContent Decision(string password) =>
            new(new Dictionary<string, string> { ["decision"] = "approve", ["password"] = password });
    }

    private static ElicitResult Answer(string action, bool? confirm) => new()
    {
        Action = action,
        Content = confirm is null
            ? null
            : new Dictionary<string, JsonElement> { ["confirm"] = JsonSerializer.SerializeToElement(confirm.Value) },
    };

    private static JsonNode Json(CallToolResult result)
    {
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(text.StartsWith('{'), text);
        return JsonNode.Parse(text)!;
    }
}

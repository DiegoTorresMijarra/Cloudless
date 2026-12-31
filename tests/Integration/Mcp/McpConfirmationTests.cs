using System.ComponentModel;
using System.Net;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Mcp;
using DeviceCloud.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0283 in the adapter: <see cref="McpConfirmation"/> with a tool that only exists here and the client of the SDK.</summary>
public sealed class McpConfirmationTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Tool = "probe_confirm";
    private const string Question = "¿Borrar «informe»?";

    [Fact]
    public async Task A_confirmation_runs_the_tool_once_and_the_person_reads_the_text_of_the_server()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, Accept(true));

        var result = await ai.CallToolAsync(Tool, Args("a"));

        Assert.Equal("done", Status(result));
        Assert.Equal(1, w.State.Executions);
        Assert.Equal([Question], w.Asked);
    }

    [Theory]
    [InlineData("decline", null)]
    [InlineData("cancel", null)]
    [InlineData("accept", "false")]
    [InlineData("accept", "\"true\"")]
    [InlineData("accept", null)]
    public async Task Anything_but_a_yes_does_not_run_and_spends_the_token(string action, string? confirm)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, Answer(action, confirm));

        var result = await ai.CallToolAsync(Tool, Args("a"));
        var retried = await ai.CallToolAsync(Retry("a", w.Recorder.Token, Accept(true)));

        Assert.Equal((false, "cancelled_by_user"), (result.IsError == true, Status(result)));
        Assert.Equal("confirmation_invalid", Code(retried));
        Assert.Equal(0, w.State.Executions);
        Assert.Equal([("Denied", Tool, "replayed")], await w.RejectionsAsync());
    }

    [Fact]
    public async Task A_used_confirmation_is_replayed_also_after_a_restart_of_the_Host()
    {
        var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, Accept(true));
        await ai.CallToolAsync(Tool, Args("a"));
        var token = w.Recorder.Token;

        var again = await ai.CallToolAsync(Retry("a", token, Accept(true)));
        var secret = w.Secrets[0];
        await using var restarted = await w.RestartAsync();
        var after = await (await restarted.ConnectAsync(secret, Accept(true))).CallToolAsync(Retry("a", token, Accept(true)));

        Assert.Equal("confirmation_invalid", Code(again));
        Assert.Equal("confirmation_invalid", Code(after));
        Assert.Equal(0, restarted.State.Executions);
        Assert.All(await restarted.RejectionsAsync(), r => Assert.Equal("replayed", r.Reason));
        Assert.NotEmpty(await restarted.RejectionsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Other_arguments_or_something_else_shown_are_params_changed(bool otherArguments)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, Accept(true));
        var token = await w.AskedTokenAsync(ai, "a");

        if (!otherArguments)
            w.State.Files = 2; // what the person was shown is no longer what would happen
        var result = await ai.CallToolAsync(Retry(otherArguments ? "b" : "a", token, Accept(true)));

        Assert.Equal("confirmation_invalid", Code(result));
        Assert.Equal(0, w.State.Executions);
        Assert.Equal([("Denied", Tool, "params_changed")], await w.RejectionsAsync());
    }

    [Fact]
    public async Task The_confirmation_of_another_Token_is_refused_without_saying_whose_it_was()
    {
        await using var w = await WorldAsync();
        var first = await w.ClientAsync(oob: false, Accept(true));
        var token = await w.AskedTokenAsync(first, "a");
        var second = await w.ClientAsync(oob: false, Accept(true));

        var result = await second.CallToolAsync(Retry("a", token, Accept(true)));

        Assert.Equal("confirmation_invalid", Code(result));
        // The code and a fixed message, nothing else: nothing about the Token that was asked.
        Assert.Equal(["code", "message"], result.StructuredContent!.Value.EnumerateObject().Select(p => p.Name));
        Assert.Equal("La confirmación no es válida. Vuelve a pedir la acción.", Text(result, "message"));
        Assert.Equal(0, w.State.Executions);
        Assert.Equal([("Denied", Tool, "other_credential")], await w.RejectionsAsync());
    }

    [Theory]
    [InlineData(true, "expired")]
    [InlineData(false, "bad_signature")]
    public async Task An_old_or_altered_confirmation_is_refused(bool old, string reason)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, Accept(true));
        var token = await w.AskedTokenAsync(ai, "a");

        if (old)
            w.Clock.Skew = TimeSpan.FromMinutes(6);
        else
            token = token[..20] + (token[20] == 'A' ? 'B' : 'A') + token[21..];
        var result = await ai.CallToolAsync(Retry("a", token, Accept(true)));

        Assert.Equal("confirmation_invalid", Code(result));
        Assert.Equal(0, w.State.Executions);
        Assert.Equal([("Denied", Tool, reason)], await w.RejectionsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_state_without_an_answer_or_an_answer_without_a_state_is_refused_and_not_asked_again(bool state)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, Accept(true));
        var token = await w.AskedTokenAsync(ai, "a");
        var call = Retry("a", token, Accept(true));
        if (state)
            call.InputResponses = null;
        else
            call.RequestState = null;

        var result = await ai.CallToolAsync(call);

        Assert.Equal("confirmation_invalid", Code(result));
        Assert.Equal(0, w.State.Executions);
        Assert.Single(w.Asked); // only the one that produced the token
    }

    [Theory]
    [InlineData(true, true, null)] // a Token that requires out of band approval (the default)
    [InlineData(false, false, null)] // a client without form elicitation
    [InlineData(false, true, "2025-11-25")] // a protocol without MRTR
    public async Task Where_nobody_can_be_asked_the_tool_goes_out_of_band(bool oob, bool elicitation, string? protocol)
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob, elicitation ? Accept(true) : null, protocol);

        var result = await ai.CallToolAsync(Tool, Args("a"));

        Assert.Equal((false, "approval_required"), (result.IsError == true, Status(result)));
        Assert.Equal(0, w.State.Executions);
        Assert.Empty(w.Asked);
    }

    private static Dictionary<string, object?> Args(string target) => new() { ["target"] = target };

    internal static ElicitResult Accept(bool yes) => Answer("accept", yes ? "true" : "false");

    private static ElicitResult Answer(string action, string? confirm) => new()
    {
        Action = action,
        Content = confirm is null ? null : new Dictionary<string, JsonElement> { ["confirm"] = JsonElement.Parse(confirm) },
    };

    internal static CallToolRequestParams Retry(string target, string token, ElicitResult answer) => new()
    {
        Name = Tool,
        Arguments = new Dictionary<string, JsonElement> { ["target"] = JsonSerializer.SerializeToElement(target) },
        RequestState = token,
        InputResponses = new Dictionary<string, InputResponse> { ["confirm"] = InputResponse.FromElicitResult(answer) },
    };

    private static string? Status(CallToolResult result) => Text(result, "status");

    private static string? Code(CallToolResult result) => Text(result, "code");

    private static string? Text(CallToolResult result, string property) =>
        result.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString() : null;

    private Task<World> WorldAsync() => WorldAsync(fixture);

    internal static async Task<World> WorldAsync(IdentityDatabaseFixture fixture, Dictionary<string, string>? settings = null)
    {
        var world = new World(fixture, new ProbeState(), new Recorder(), new SkewClock());
        await world.StartAsync(database: null, settings);
        await SeedUserAsync(world.Mcp.Host, "root", IdentityRole.Superadmin);
        var ana = await SeedUserAsync(world.Mcp.Host, "ana", IdentityRole.User);
        var space = await SendAsync(world.Mcp.Host, HttpMethod.Post, "/api/spaces", new { name = "Ana", ownerUserId = ana.Value },
            await LoginAsync(world.Mcp.Host, "root"));
        Assert.Equal(HttpStatusCode.Created, space.StatusCode);
        world.Root = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid();
        return world;
    }

    internal sealed class World(IdentityDatabaseFixture fixture, ProbeState state, Recorder recorder, SkewClock clock) : IAsyncDisposable
    {
        private readonly List<McpClient> _clients = [];

        public McpHost Mcp { get; private set; } = null!;
        public ProbeState State => state;
        public Recorder Recorder => recorder;
        public SkewClock Clock => clock;
        public Guid Root { get; set; }
        public List<string> Secrets { get; } = [];
        public List<string> Asked { get; } = [];

        public async Task StartAsync(string? database, Dictionary<string, string>? settings = null) =>
            Mcp = await McpHost.StartAsync(fixture, harness: false, settings: settings, clock: clock, database: database, configure: services =>
            {
                services.AddSingleton(state);
                services.AddMcpServer().WithTools<ConfirmTools>();
                Record(services, recorder);
            });

        public async Task<World> RestartAsync()
        {
            await CloseAsync();
            var next = new World(fixture, new ProbeState(), new Recorder(), new SkewClock());
            await next.StartAsync(Mcp.Database);
            return next;
        }

        /// <summary>A new ai Token of ana and its client.</summary>
        public async Task<McpClient> ClientAsync(bool oob, ElicitResult? answer, string? protocol = null)
        {
            var issued = await SendAsync(Mcp.Host, HttpMethod.Post, "/api/tokens",
                new
                {
                    name = $"ia-{Secrets.Count}", kind = "ai", scopeNodeIds = new[] { Root }, scopeActions = new[] { "read", "delete" },
                    expiresAt = DateTimeOffset.UtcNow.AddDays(30), requireOutOfBandApproval = oob,
                }, await LoginAsync(Mcp.Host, "ana"));
            Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
            Secrets.Add((await JsonAsync(issued)).GetProperty("token").GetString()!);
            return await ConnectAsync(Secrets[^1], answer, protocol);
        }

        public async Task<McpClient> ConnectAsync(string secret, ElicitResult? answer, string? protocol = null)
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {secret}" },
            }, Mcp.Host.SecureClient());
            var options = new McpClientOptions { ProtocolVersion = protocol };
            if (answer is not null)
            {
                options.Handlers.ElicitationHandler = (parameters, _) =>
                {
                    Asked.Add(parameters!.Message);
                    return ValueTask.FromResult(answer);
                };
            }

            var client = await McpClient.CreateAsync(transport, options);
            _clients.Add(client);
            return client;
        }

        /// <summary>Gets a token that has not been spent: the person is asked and the answer never reaches the server.</summary>
        public async Task<string> AskedTokenAsync(McpClient client, string target)
        {
            // The first call is answered with something else shown, so that the retry of the SDK leaves the nonce unspent.
            State.ChangeAfterAsking = true;
            await client.CallToolAsync(Tool, Args(target));
            var token = Recorder.Token;
            State.ChangeAfterAsking = false;
            State.Files = 1;
            await ForgetRejectionsAsync();
            return token;
        }

        public async Task<List<(string Outcome, string Tool, string Reason)>> RejectionsAsync()
        {
            await using var connection = new NpgsqlConnection(fixture.ConnectionStringFor(Mcp.Database));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("""
                SELECT "Outcome"::text, "Details"->'data'->>'tool', "Details"->'data'->>'reason', "RepeatCount" FROM audit.audit_entries
                WHERE "Action" = 'mcp.confirmation.rejected' ORDER BY "At"
                """, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<(string, string, string)>();
            while (await reader.ReadAsync())
                // Rejections of the same tool and reason share an entry: one row per rejection, whatever the entry.
                rows.AddRange(Enumerable.Repeat((reader.GetString(0), reader.GetString(1), reader.GetString(2)), reader.GetInt32(3)));
            return rows.Skip(_forgotten).ToList();
        }

        private int _forgotten;

        private async Task ForgetRejectionsAsync()
        {
            _forgotten = 0;
            _forgotten = (await RejectionsAsync()).Count;
        }

        private async Task CloseAsync()
        {
            foreach (var client in _clients)
                await client.DisposeAsync();
            _clients.Clear();
            await Mcp.DisposeAsync();
        }

        public async ValueTask DisposeAsync() => await CloseAsync();

        private static void Record(IServiceCollection services, Recorder recorder)
        {
            var real = services.Single(s => s.ServiceType == typeof(IApprovalsFacade));
            services.Remove(real);
            services.Add(new ServiceDescriptor(typeof(IApprovalsFacade),
                sp => new RecordingFacade((IApprovalsFacade)(real.ImplementationFactory?.Invoke(sp)
                    ?? ActivatorUtilities.CreateInstance(sp, real.ImplementationType!)), recorder),
                real.Lifetime));
        }
    }

    public sealed class Recorder
    {
        public string Token { get; set; } = "";
    }

    private sealed class RecordingFacade(IApprovalsFacade real, Recorder recorder) : IApprovalsFacade
    {
        public Task<RequesterApproval?> GetForRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct) =>
            real.GetForRequesterAsync(requester, approvalId, ct);

        public Task<CancelResult> CancelByRequesterAsync(CurrentPrincipal requester, Guid approvalId, CancellationToken ct) =>
            real.CancelByRequesterAsync(requester, approvalId, ct);

        public Task<RequestApprovalResult> RequestAsync(CurrentPrincipal requester, string operation, JsonElement parameters,
            string? mcpCallId, CancellationToken ct, bool deliverAsTask = false, Func<CancellationToken, Task>? beforePrepare = null) =>
            real.RequestAsync(requester, operation, parameters, mcpCallId, ct, deliverAsTask, beforePrepare);

        public async Task<string> IssueConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash, CancellationToken ct) =>
            recorder.Token = await real.IssueConfirmationAsync(requester, tool, paramsHash, ct);

        public Task<ConfirmationRedemption> RedeemConfirmationAsync(CurrentPrincipal requester, string tool, string paramsHash,
            string token, CancellationToken ct) => real.RedeemConfirmationAsync(requester, tool, paramsHash, token, ct);
    }

    public sealed class ProbeState
    {
        public int Executions { get; set; }
        public int Files { get; set; } = 1;
        public bool ChangeAfterAsking { get; set; }
    }

    public sealed class SkewClock : TimeProvider
    {
        public TimeSpan Skew { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Skew;
    }

    [McpServerToolType]
    public sealed class ConfirmTools(ProbeState state)
    {
        [McpServerTool(Name = Tool), Description("Prueba.")]
        public async Task<CallToolResult> Confirm(RequestContext<CallToolRequestParams> context, string target,
            CancellationToken ct)
        {
            if (state.ChangeAfterAsking && context.Params?.RequestState is not null)
                state.Files = 2;
            var stop = await McpConfirmation.AskAsync(context, new { name = "informe", state.Files }, Question,
                () => Task.FromResult(ToolResults.Ok(new { status = "approval_required" })), ct);
            if (stop is not null)
                return stop;

            state.Executions++;
            return ToolResults.Ok(new { status = "done", target });
        }
    }
}

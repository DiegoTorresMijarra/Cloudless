using System.Text;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0266: a tool that outlives its request still has its services and its principal.</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string LateAction = "test.committed";

    private sealed class CommitProbe
    {
        public TaskCompletionSource<string?> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [McpServerToolType]
    private sealed class CommitTools(ToolGate gate)
    {
        /// <summary>"Commits", waits for the response to be gone and only then audits, as a use case does.</summary>
        [McpServerTool(Name = "commit_probe")]
        public async Task<string> Commit(IAuditLog audit, ICurrentPrincipalAccessor principals, IHttpContextAccessor http, AuditDbContext database, CommitProbe probe)
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task;
            try
            {
                // The request has ended, its services are disposed, once the accessor forgets it.
                while (http.HttpContext is not null)
                    await Task.Delay(10);

                await database.Entries.CountAsync(); // a scoped context, as the use cases have
                var who = principals.Current ?? throw new InvalidOperationException("no principal");
                await audit.RecordAsync(new AuditRecord(DateTimeOffset.UtcNow, new AuditPrincipal(AuditPrincipalType.User, who.UserId),
                    LateAction, AuditOutcome.Succeeded, null, null, new Dictionary<string, string>(), null), CancellationToken.None);
                probe.Finished.TrySetResult(null);
            }
            catch (Exception e)
            {
                probe.Finished.TrySetResult($"{e.GetType().Name}: {e.Message}");
            }

            return "done";
        }
    }

    private static HttpContent CommitCall() => new StringContent(
        """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"commit_probe","arguments":{}}}""", Encoding.UTF8, "application/json");

    private static async Task AssertLateAuditAsync(OidcTestHost host, ToolGate gate, CommitProbe probe)
    {
        gate.Release.TrySetResult();
        Assert.Null(await probe.Finished.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.CountAsync(e => e.Action == LateAction));
    }

    private Task<OidcTestHost> StartCommitAsync(ManualClock clock, ToolGate gate, CommitProbe probe) =>
        StartAsync(settings: new() { ["Mcp:ToolTimeout"] = "00:01:00" }, clock: clock, configure: s =>
        {
            s.AddSingleton(gate);
            s.AddSingleton(probe);
            s.AddMcpServer().WithTools<CommitTools>();
        });

    [Fact]
    public async Task A_tool_that_passes_the_time_limit_can_still_audit()
    {
        var (clock, gate, probe) = (new ManualClock(), new ToolGate(), new CommitProbe());
        await using var host = await StartCommitAsync(clock, gate, probe);
        var token = await AiTokenAsync(host, await DiegoAsync(host));

        var pending = McpAsync(host, [$"Bearer {token}"], content: CommitCall());
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromSeconds(61));
        using var response = await pending;
        Assert.Contains("timeout", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await AssertLateAuditAsync(host, gate, probe);
    }

    [Fact]
    public async Task A_tool_whose_client_disconnects_can_still_audit()
    {
        var (clock, gate, probe) = (new ManualClock(), new ToolGate(), new CommitProbe());
        await using var host = await StartCommitAsync(clock, gate, probe);
        var token = await AiTokenAsync(host, await DiegoAsync(host));

        using var client = host.ClientAt("https://localhost");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://localhost/mcp") { Content = CommitCall() };
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        using var gone = new CancellationTokenSource();
        var pending = client.SendAsync(request, gone.Token);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        await AssertLateAuditAsync(host, gate, probe);
    }

    [Fact]
    public async Task A_tool_that_never_ends_does_not_hold_the_server_back_from_stopping()
    {
        var (clock, gate) = (new ManualClock(), new ToolGate());
        var host = await StartCommitAsync(clock, gate, new CommitProbe());
        var token = await AiTokenAsync(host, await DiegoAsync(host));

        var pending = McpAsync(host, [$"Bearer {token}"], content: CommitCall());
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        clock.Advance(TimeSpan.FromSeconds(61));
        (await pending).Dispose();

        await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30)); // the gate is never released
    }
}

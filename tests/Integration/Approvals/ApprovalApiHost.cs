using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>The files of the folder that the test operation describes, and what the executor was asked to run.</summary>
internal sealed class ApprovalProbe
{
    public int Files { get; set; } = 10;
    public ConcurrentQueue<(Guid Id, ApprovalStatus Status, Guid Approver)> Executions { get; } = new();

    /// <summary>When set, the description waits for that many callers: they all pass the checks before any decides.</summary>
    public Barrier? Describing { get; set; }

    public bool Sensitive { get; set; }
}

internal sealed class FolderOperation(ApprovalProbe probe) : IApprovalOperation
{
    public static readonly Guid Node = Guid.Parse("55555555-5555-5555-5555-555555555555");

    public string Operation => "test.noop";
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;
    public bool RequiresReauthentication => probe.Sensitive;

    public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Task.FromResult<ApprovalPreparation>(new ApprovalPreparation.Ok([Node], Json($$"""[{"id":"{{Node}}","version":1}]"""),
            "Operación de prueba", AiText.Of(("Motivo", "porque sí"))));

    public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        var view = new ApprovalView(Json($$"""{"folder":"Fotos","files":{{probe.Files}}}"""), $"files-{probe.Files}");
        if (probe.Describing is { } barrier)
            return Task.Run(() => { Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30))); return view; }, ct);
        return Task.FromResult(view);
    }

    public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => throw new NotSupportedException();

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        throw new NotSupportedException();

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

internal sealed class ProbeExecutor(ApprovalProbe probe) : IApprovalExecutor
{
    public Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, System.Text.Json.JsonElement? shown, CancellationToken ct)
    {
        probe.Executions.Enqueue((request.Id, request.Status, approver.UserId));
        return Task.FromResult(new ApprovalOutcome(ApprovalStatus.Succeeded));
    }
}

internal sealed class AdjustableTime : TimeProvider
{
    public TimeSpan Offset { get; set; }
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
}

/// <summary>A Host over its own database with the test operation and, unless asked otherwise, the test executor.</summary>
internal sealed class ApprovalApiHost : IAsyncDisposable
{
    private readonly string _connectionString;

    private ApprovalApiHost(OidcTestHost host, string connectionString, ApprovalProbe probe) =>
        (Host, _connectionString, Probe) = (host, connectionString, probe);

    public OidcTestHost Host { get; }
    public ApprovalProbe Probe { get; }
    public string ConnectionString => _connectionString;
    public string Database => new NpgsqlConnectionStringBuilder(_connectionString).Database!;

    public static async Task<ApprovalApiHost> StartAsync(IdentityDatabaseFixture fixture, bool executor = true,
        TimeProvider? time = null, Action<IServiceCollection>? configure = null, string? restartOver = null,
        IReadOnlyDictionary<string, string>? settings = null)
    {
        var database = restartOver ?? $"approvals_api_{Guid.NewGuid():N}";
        if (restartOver is null)
        {
            await using var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var probe = new ApprovalProbe();
        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString,
            settings: new Dictionary<string, string>(settings ?? new Dictionary<string, string>()) { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: services =>
            {
                services.AddSingleton(probe);
                services.AddScoped<IApprovalOperation, FolderOperation>();
                if (executor) services.AddScoped<IApprovalExecutor, ProbeExecutor>();
                configure?.Invoke(services);
            }, clock: time);
        return new ApprovalApiHost(host, connectionString, probe);
    }

    /// <summary>A request of the AI of <paramref name="owner"/>, through the facade that MCP calls.</summary>
    public async Task<ApprovalSummary> RequestAsync(Guid owner, int number = 1)
    {
        await using var scope = Host.Factory.Services.CreateAsyncScope();
        var requester = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), owner, GlobalRole.User,
            new TokenScope([FolderOperation.Node], []), null, null) { TokenKind = TokenCredentialKind.Ai };
        var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(requester, "test.noop",
            FolderOperation.Json($$"""{"number":{{number}}}"""), null, CancellationToken.None);
        return Assert.IsType<RequestApprovalResult.Created>(result).Approval;
    }

    public async Task<ApprovalRequest> GetAsync(Guid id)
    {
        await using var scope = Host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IApprovalRepository>().GetAsync(id, CancellationToken.None))!;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? bearer, string? ifMatch = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        if (ifMatch is not null) Assert.True(request.Headers.TryAddWithoutValidation("If-Match", ifMatch));
        return await Host.SecureClient().SendAsync(request);
    }

    public async Task<HttpResponseMessage> ApproveAsync(Guid id, string? bearer, string? ifMatch = "\"1\"", string viewHash = "files-10",
        string? paramsHash = null, string? reauthProof = null) =>
        await SendAsync(HttpMethod.Post, $"/api/approvals/{id}/approve", bearer, ifMatch,
            new { paramsHash = paramsHash ?? (await GetAsync(id)).ParamsHash, viewHash, reauthProof });

    public Task<HttpResponseMessage> RejectAsync(Guid id, string? bearer, string? ifMatch = "\"1\"") =>
        SendAsync(HttpMethod.Post, $"/api/approvals/{id}/reject", bearer, ifMatch);

    public async Task<IReadOnlyList<(string Action, string Outcome)>> AuditAsync(Guid target)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"Action\", \"Outcome\" FROM audit.audit_entries WHERE \"TargetId\" = @id ORDER BY \"At\"", connection);
        command.Parameters.AddWithValue("id", target);
        await using var reader = await command.ExecuteReaderAsync();
        var entries = new List<(string, string)>();
        while (await reader.ReadAsync())
            entries.Add((reader.GetString(0), reader.GetString(1)));
        return entries;
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
    }
}

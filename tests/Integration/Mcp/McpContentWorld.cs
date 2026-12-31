using System.Text.Json;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>ana owns a Space with the folders "Docs" (the scope of her tokens) and "Privado", for the tools that read the content of a File.</summary>
internal sealed class McpContentWorld : IAsyncDisposable
{
    private McpHost _mcp = null!;
    private IdentityDatabaseFixture _fixture = null!;
    private string _bearer = "";
    private Guid _user;
    private int _tokens;

    public SpyBlobStore Blobs { get; private set; } = null!;
    public Guid Docs { get; private set; }
    public Guid Private { get; private set; }

    public static async Task<McpContentWorld> StartAsync(IdentityDatabaseFixture fixture, Dictionary<string, string>? settings = null)
    {
        var world = new McpContentWorld { _fixture = fixture };
        var values = settings ?? [];
        values["Mcp:RateLimit:ExpensiveCallsPerMinute"] = "200";
        world._mcp = await McpHost.StartAsync(fixture, harness: false, settings: values, clock: new MidWindowClock(), configure: services =>
        {
            // The tests count the reads of the tools: the thumbnail job reads the images of the world whenever it gets to them.
            services.Remove(services.Single(d => d.ImplementationType == typeof(DeviceCloud.Jobs.Maintenance.ThumbnailWorkerService)));
            var real = services.Last(d => d.ServiceType == typeof(IBlobStore));
            services.Remove(real);
            services.AddSingleton<IBlobStore>(sp => world.Blobs = new SpyBlobStore((IBlobStore)(real.ImplementationInstance
                ?? real.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, real.ImplementationType!))));
        });
        var host = world._mcp.Host;
        world._user = (await SeedUserAsync(host, "ana", IdentityRole.User)).Value;
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        world._bearer = await LoginAsync(host, "ana");
        var space = await JsonAsync(await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Casa", ownerUserId = world._user },
            await LoginAsync(host, "root")));
        var root = space.GetProperty("rootNodeId").GetGuid();
        world.Docs = await world.FolderAsync(root, "Docs");
        world.Private = await world.FolderAsync(root, "Privado");
        return world;
    }

    public async Task<Guid> FolderAsync(Guid parent, string name) =>
        (await JsonAsync(await SendAsync(_mcp.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, _bearer))).GetProperty("id").GetGuid();

    /// <summary>A File of <see cref="Docs"/> (or of <paramref name="folder"/>); writing the same name again adds a Version.</summary>
    public async Task<(Guid Node, Guid Version)> WriteAsync(string name, byte[] content, Guid? folder = null)
    {
        await using var scope = _mcp.Host.Factory.Services.CreateAsyncScope();
        var owner = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.User, _user, _user, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        var written = Assert.IsType<InlineWriteResult.Written>(await scope.ServiceProvider.GetRequiredService<WriteInlineFile>()
            .WriteAsync(owner, new InlineWriteRequest(folder ?? Docs, name, NamePolicy.AddVersion), content, confirm: false, null, CancellationToken.None));
        return (written.NodeId, written.VersionId);
    }

    /// <summary>A new ai Token over <see cref="Docs"/> and its client.</summary>
    public async Task<McpClient> ClientAsync(params string[] actions)
    {
        var created = await JsonAsync(await SendAsync(_mcp.Host, HttpMethod.Post, "/api/tokens", new
        {
            name = $"agente {++_tokens}", kind = "ai", scopeNodeIds = new[] { Docs }, scopeActions = actions.Length == 0 ? ["read"] : actions,
            expiresAt = DateTimeOffset.UtcNow.AddDays(1), requireOutOfBandApproval = false,
        }, _bearer));
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {created.GetProperty("token").GetString()}" },
        }, _mcp.Host.SecureClient());
        return await McpClient.CreateAsync(transport);
    }

    /// <summary>The <c>data</c> of every entry of an audit action, oldest first.</summary>
    public async Task<List<JsonElement>> AuditAsync(string action)
    {
        await using var db = NpgsqlDataSource.Create(_fixture.ConnectionStringFor(_mcp.Database));
        await using var command = db.CreateCommand("""SELECT "Details"->'data' FROM audit.audit_entries WHERE "Action" = $1 ORDER BY "At", "Id" """);
        command.Parameters.AddWithValue(action);
        var rows = new List<JsonElement>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(JsonDocument.Parse(reader.GetString(0)).RootElement.Clone());
        return rows;
    }

    public async ValueTask DisposeAsync() => await _mcp.DisposeAsync();

    public static JsonElement Data(CallToolResult result) => result.StructuredContent!.Value;

    public static string? Str(JsonElement element, string property) => element.TryGetProperty(property, out var value) ? value.GetString() : null;

    public static Dictionary<string, object?> Args(params (string Name, object? Value)[] values) => values.ToDictionary(v => v.Name, v => v.Value);
}

/// <summary>The real store, counting the reads; it can hold them or lose a Blob.</summary>
internal sealed class SpyBlobStore(IBlobStore inner) : IBlobStore
{
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);
    public bool Missing { get; set; }

    /// <summary>While set, a read waits here after saying so in <see cref="Held"/>.</summary>
    public TaskCompletionSource? Gate { get; set; }
    public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
    {
        Interlocked.Increment(ref _reads);
        if (Gate is { } gate)
        {
            Held.TrySetResult();
            await gate.Task.WaitAsync(ct);
        }

        return Missing ? throw new BlobNotFoundException(hash) : await inner.OpenReadAsync(hash, range, ct);
    }

    public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => inner.ExistsAsync(hash, ct);
    public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => inner.PutAsync(hash, content, size, ct);
    public Task DeleteAsync(BlobHash hash, CancellationToken ct) => inner.DeleteAsync(hash, ct);
    public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
}

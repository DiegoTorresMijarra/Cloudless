using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>One PostgreSQL container for the Storage persistence tests; every test gets its own migrated database.</summary>
public sealed class StorageDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private int _databases;

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    /// <summary>Creates an empty database, registers the module on it and applies the migrations.</summary>
    public async Task<StorageTestDatabase> CreateAsync(Action<IServiceCollection>? customize = null, TransactionRetrySettings? retry = null)
    {
        var name = $"storage_{Interlocked.Increment(ref _databases)}_{Guid.NewGuid():N}";
        var admin = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.Equal(0, admin.ExitCode);

        var hook = new ScriptedLockHook();
        var services = new ServiceCollection();
        services.AddSingleton<IStorageLockHook>(hook);
        services.AddSingleton<IStorageSettings>(new FixedSettings(new StorageSettingsSnapshot
        {
            TransactionRetry = retry ?? new TransactionRetrySettings(3, TimeSpan.FromMilliseconds(10)),
        }));
        customize?.Invoke(services);
        services.AddStoragePersistence(o => o.ConnectionString = ConnectionStringFor(name));
        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<StorageMigrator>().MigrateAsync(CancellationToken.None);
        return new StorageTestDatabase(provider, hook, ConnectionStringFor(name));
    }
}

public sealed class StorageTestDatabase(ServiceProvider provider, ScriptedLockHook hook, string connectionString) : IAsyncDisposable
{
    public ScriptedLockHook Hook { get; } = hook;
    public string ConnectionString { get; } = connectionString;
    public ServiceProvider Provider { get; } = provider;

    /// <summary>A new DI scope: its own DbContext and repositories, as one request would have.</summary>
    public AsyncServiceScope Scope() => Provider.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
        Npgsql.NpgsqlConnection.ClearPool(connection); // each test has its own database: do not leave its idle connections to the container limit
    }

    /// <summary>Runs one SQL statement that returns a single value, on its own connection.</summary>
    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}

internal sealed class FixedSettings(StorageSettingsSnapshot snapshot) : IStorageSettings
{
    public StorageSettingsSnapshot Current { get; } = snapshot;
}

/// <summary>Test seam: a test sets <see cref="OnLock"/> to pause a transaction right after one of its locks (issue 0044).</summary>
public sealed class ScriptedLockHook : IStorageLockHook
{
    public Func<string, string, CancellationToken, Task>? OnLock { get; set; }

    public Task AfterLockAsync(string point, string key, CancellationToken ct) => OnLock?.Invoke(point, key, ct) ?? Task.CompletedTask;
}

/// <summary>Builds and persists small trees through the repositories.</summary>
internal sealed class TreeDriver(StorageTestDatabase db)
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    public const int MaxDepth = 128;

    public Space Space { get; private set; } = null!;
    public Node Root { get; private set; } = null!;
    public UserId Owner { get; } = new(Guid.NewGuid());

    public async Task<TreeDriver> CreateSpaceAsync(string name = "Space")
    {
        (Space, Root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, Owner, null, null, 30, Now);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(Space, Root, CancellationToken.None);
        return this;
    }

    /// <summary>Inserts a child the way a use case does: lock the parent for insert, create the Node, add it.</summary>
    public async Task<Node> AddAsync(Node parent, string name, NodeKind kind = NodeKind.Folder, NodeId? id = null)
    {
        await using var scope = db.Scope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var lockedParent = await nodes.LockParentForInsertAsync(parent.Id, ct) ?? throw new InvalidOperationException("no parent");
            var ancestors = (await nodes.GetAncestorsAsync(lockedParent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
            var child = Node.CreateChild(id ?? NodeId.New(), kind, NodeName.Create(name), lockedParent, ancestors, MaxDepth,
                kind == NodeKind.DeviceRoot ? new DeviceId(Guid.NewGuid()) : null, Now);
            await nodes.AddAsync(child, ct);
            return child;
        }, CancellationToken.None);
    }

    public async Task<Node> GetAsync(Node node)
    {
        await using var scope = db.Scope();
        return (await scope.ServiceProvider.GetRequiredService<INodeRepository>().GetAsync(node.Id, CancellationToken.None))!;
    }

    public async Task MoveAsync(Node node, Node newParent, string? name = null)
    {
        await using var scope = db.Scope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            await nodes.LockTreeAsync(Space.Id, ct);
            await nodes.MoveAsync(node.Id, newParent.Id, name is null ? node.Name : NodeName.Create(name), ct);
            return 0;
        }, CancellationToken.None);
    }

    public async Task TrashAsync(Node node)
    {
        await using var scope = db.Scope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            await nodes.LockTreeAsync(Space.Id, ct);
            await nodes.LockSubtreeForUpdateAsync(node.Id, ct);
            await nodes.TrashSubtreeAsync(node.Id, PrincipalRef.ForUser(Owner), Now, ct);
            return 0;
        }, CancellationToken.None);
    }

    /// <summary>The principal of <see cref="Owner"/> as a PWA session would present it.</summary>
    public CurrentPrincipal OwnerPrincipal => new(DeviceCloud.Identity.Contracts.PrincipalType.User, Owner.Value, Owner.Value,
        DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    /// <summary>
    /// Like <see cref="TrashAsync"/> but through the real use case (issue 0061), which follows the protocol of storage.md 6.4 itself. The
    /// database needs the ports it asks for: authorization, audit and events.
    /// </summary>
    public async Task<TrashedNode> TrashWithUseCaseAsync(Node node)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<NodeTrash>().TrashAsync(OwnerPrincipal, node.Id.Value, null, CancellationToken.None);
    }

    public async Task<IReadOnlyList<(Guid Node, int Depth)>> AncestorsAsync(Node node)
    {
        await using var scope = db.Scope();
        var list = await scope.ServiceProvider.GetRequiredService<INodeRepository>().GetAncestorsAsync(node.Id, CancellationToken.None);
        return list.Select(a => (a.Node.Id.Value, a.Depth)).ToList();
    }
}

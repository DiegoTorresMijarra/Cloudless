using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Jobs.Maintenance;
using DeviceCloud.Unit.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0091: the periodic pass of <c>ReconcileAcl</c> runs after the startup delay and every configured interval, without the wall clock.</summary>
public class ReconcileAclJobServiceTests
{
    private sealed class Settings(TimeSpan interval) : IAuthorizationSettings
    {
        public AuthorizationSettingsSnapshot Current { get; } = new() { MaintenanceReconcileInterval = interval };
    }

    private sealed class Sut(IServiceScopeFactory scopes, IAuthorizationSettings settings, FakeTimeProvider time, CancellationTokenSource stop, int passes)
        : ReconcileAclJobService(scopes, settings, time, NullLogger<ReconcileAclJobService>.Instance)
    {
        public List<TimeSpan> Waits { get; } = [];

        protected override Task WaitAsync(TimeSpan delay, CancellationToken ct)
        {
            Waits.Add(delay);
            if (Waits.Count > passes)
                stop.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task RunAsync(CancellationToken ct) => ExecuteAsync(ct);
    }

    private readonly CleanupAcls _acls = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));

    private ServiceProvider Provider(CleanupStorage storage)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new ReconcileAcl(_acls, new CleanupAssignments(), new CleanupIdentity(), storage, new CleanupUnitOfWork(), new CleanupCache(),
            new CleanupAudit(), new CleanupEvents(), _time));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task It_waits_the_startup_delay_then_reconciles_once_per_interval()
    {
        _acls.Rows[Guid.NewGuid()] = Guid.NewGuid();
        using var provider = Provider(new CleanupStorage());
        using var stop = new CancellationTokenSource();
        var sut = new Sut(provider.GetRequiredService<IServiceScopeFactory>(), new Settings(TimeSpan.FromDays(3)), _time, stop, passes: 2);

        await sut.RunAsync(stop.Token);

        Assert.Equal([ReconcileAclJobService.StartupDelay, TimeSpan.FromDays(3), TimeSpan.FromDays(3)], sut.Waits);
        Assert.Empty(_acls.Rows);
    }

    [Fact]
    public async Task A_failed_pass_returns_null_and_does_not_throw()
    {
        var services = new ServiceCollection();
        services.AddScoped<ReconcileAcl>(_ => throw new InvalidOperationException("boom"));
        using var provider = services.BuildServiceProvider();
        using var stop = new CancellationTokenSource();
        var sut = new Sut(provider.GetRequiredService<IServiceScopeFactory>(), new Settings(TimeSpan.FromDays(1)), _time, stop, passes: 1);

        Assert.Null(await sut.RunOnceAsync(CancellationToken.None));
    }
}

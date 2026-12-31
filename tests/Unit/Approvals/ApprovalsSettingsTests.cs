using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Settings;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0270: ranges of the settings (approvals.md section 11).</summary>
public class ApprovalsSettingsTests
{
    private static ApprovalsSettingsSnapshot With(string name, double value) => name switch
    {
        "Lifetime" => new() { Lifetime = TimeSpan.FromMinutes(value) },
        "MaxPendingPerCredential" => new() { MaxPendingPerCredential = (int)value },
        "MaxPendingPerUser" => new() { MaxPendingPerUser = (int)value },
        "ExecutingStaleAfter" => new() { ExecutingStaleAfter = TimeSpan.FromMinutes(value), ExecutionTimeout = TimeSpan.FromSeconds(10) },
        "ExecutionTimeout" => new() { ExecutionTimeout = TimeSpan.FromSeconds(value), ExecutingStaleAfter = TimeSpan.FromMinutes(60) },
        "RetentionDays" => new() { RetentionDays = (int)value },
        "Maintenance:Interval" => new() { Maintenance = new(TimeSpan.FromSeconds(value)) },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [InlineData("Lifetime", 5, 1440)]
    [InlineData("MaxPendingPerCredential", 1, 100)]
    [InlineData("MaxPendingPerUser", 1, 1000)]
    [InlineData("ExecutingStaleAfter", 1, 60)]
    [InlineData("ExecutionTimeout", 10, 600)]
    [InlineData("RetentionDays", 7, 3650)]
    [InlineData("Maintenance:Interval", 10, 600)]
    public void A_setting_is_accepted_at_its_limits_and_rejected_beyond_them(string name, double min, double max)
    {
        Assert.Empty(ApprovalsSettingsValidator.Validate(With(name, min)));
        Assert.Empty(ApprovalsSettingsValidator.Validate(With(name, max)));
        foreach (var value in new[] { min - 1, max + 1 })
            Assert.Contains(ApprovalsSettingsValidator.Validate(With(name, value)), f => f.StartsWith($"Approvals:{name} ", StringComparison.Ordinal));
    }

    [Fact]
    public void The_execution_timeout_is_at_most_half_of_the_stale_limit()
    {
        var limit = new ApprovalsSettingsSnapshot { ExecutingStaleAfter = TimeSpan.FromMinutes(10), ExecutionTimeout = TimeSpan.FromMinutes(5) };

        Assert.Empty(ApprovalsSettingsValidator.Validate(limit));
        var failure = Assert.Single(ApprovalsSettingsValidator.Validate(limit with { ExecutionTimeout = limit.ExecutionTimeout + TimeSpan.FromSeconds(1) }));
        Assert.Contains("Approvals:ExecutionTimeout", failure);
        Assert.Contains("Approvals:ExecutingStaleAfter", failure);
    }

    private sealed class Handler(List<IApprovalsEvent> received, bool fail) : IApprovalsEventHandler<ApprovalExpired>
    {
        public Task HandleAsync(ApprovalExpired @event, CancellationToken ct)
        {
            received.Add(@event);
            return fail ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Every_handler_receives_the_event_even_if_one_of_them_fails()
    {
        var received = new List<IApprovalsEvent>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApprovalsModule();
        services.AddSingleton<IApprovalsEventHandler<ApprovalExpired>>(new Handler(received, fail: true));
        services.AddSingleton<IApprovalsEventHandler<ApprovalExpired>>(new Handler(received, fail: false));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var expired = new ApprovalExpired(Guid.NewGuid(), ApprovalFixtures.Owner);

        await scope.ServiceProvider.GetRequiredService<IApprovalsEventPublisher>().PublishAsync(expired, CancellationToken.None);

        Assert.Equal([expired, expired], received);
    }

    private sealed class CancelledHandler(CancellationTokenSource? cancel) : IApprovalsEventHandler<ApprovalExpired>
    {
        public async Task HandleAsync(ApprovalExpired @event, CancellationToken ct)
        {
            await Task.Yield();
            cancel?.Cancel();
            throw new OperationCanceledException("an internal timeout");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_handler_cancellation_stops_the_others_only_when_the_caller_cancelled(bool callerCancels)
    {
        using var caller = new CancellationTokenSource();
        var received = new List<IApprovalsEvent>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApprovalsModule();
        services.AddSingleton<IApprovalsEventHandler<ApprovalExpired>>(new CancelledHandler(callerCancels ? caller : null));
        services.AddSingleton<IApprovalsEventHandler<ApprovalExpired>>(new Handler(received, fail: false));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IApprovalsEventPublisher>();

        var error = await Record.ExceptionAsync(() => publisher.PublishAsync(new ApprovalExpired(Guid.NewGuid(), ApprovalFixtures.Owner), caller.Token));

        if (callerCancels) Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.Null(error);
        Assert.Equal(callerCancels ? 0 : 1, received.Count);
    }
}

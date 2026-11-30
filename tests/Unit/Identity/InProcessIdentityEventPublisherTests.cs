using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Infrastructure.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0026: the in-process publisher delivers to every handler and a failing handler affects nobody (Q36).</summary>
public sealed class InProcessIdentityEventPublisherTests
{
    private sealed class Recorder : IIdentityEventHandler<UserRoleChanged>
    {
        public List<UserRoleChanged> Seen { get; } = [];
        public Task HandleAsync(UserRoleChanged @event, CancellationToken ct) { Seen.Add(@event); return Task.CompletedTask; }
    }

    private sealed class Failing : IIdentityEventHandler<UserRoleChanged>
    {
        public Task HandleAsync(UserRoleChanged @event, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    private static readonly UserRoleChanged Event = new(Guid.NewGuid(), GlobalRole.User, GlobalRole.Admin, Guid.NewGuid());

    [Fact]
    public async Task A_failing_handler_is_swallowed_and_the_others_still_receive_the_event()
    {
        var recorder = new Recorder();
        var provider = new ServiceCollection()
            .AddSingleton<IIdentityEventHandler<UserRoleChanged>>(new Failing())
            .AddSingleton<IIdentityEventHandler<UserRoleChanged>>(recorder)
            .BuildServiceProvider();

        await new InProcessIdentityEventPublisher(provider, NullLogger<InProcessIdentityEventPublisher>.Instance).PublishAsync(Event, CancellationToken.None);

        Assert.Equal([Event], recorder.Seen);
    }

    [Fact]
    public async Task Publishing_without_handlers_does_nothing()
    {
        var provider = new ServiceCollection().BuildServiceProvider();

        await new InProcessIdentityEventPublisher(provider, NullLogger<InProcessIdentityEventPublisher>.Instance).PublishAsync(Event, CancellationToken.None);
    }
}

using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Infrastructure.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0048: the Storage publisher delivers to every handler; a failing handler is logged and affects nobody (Q36).</summary>
public sealed class InProcessStorageEventPublisherTests
{
    private sealed record SampleEvent(Guid Id) : IStorageEvent;

    private sealed class Recorder : IStorageEventHandler<SampleEvent>
    {
        public List<SampleEvent> Seen { get; } = [];
        public Task HandleAsync(SampleEvent @event, CancellationToken ct) { Seen.Add(@event); return Task.CompletedTask; }
    }

    private sealed class Failing : IStorageEventHandler<SampleEvent>
    {
        public Task HandleAsync(SampleEvent @event, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    private sealed class Cancelling : IStorageEventHandler<SampleEvent>
    {
        public Task HandleAsync(SampleEvent @event, CancellationToken ct) => throw new OperationCanceledException();
    }

    private sealed class CapturingLog : ILogger<InProcessStorageEventPublisher>
    {
        public List<(LogLevel Level, Exception? Error)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception));
    }

    private static readonly SampleEvent Event = new(Guid.NewGuid());

    [Fact]
    public async Task A_failing_handler_is_logged_and_the_others_still_receive_the_event()
    {
        var recorder = new Recorder();
        var log = new CapturingLog();
        var provider = new ServiceCollection()
            .AddSingleton<IStorageEventHandler<SampleEvent>>(new Failing())
            .AddSingleton<IStorageEventHandler<SampleEvent>>(recorder)
            .BuildServiceProvider();

        await new InProcessStorageEventPublisher(provider, log).PublishAsync(Event, CancellationToken.None);

        Assert.Equal([Event], recorder.Seen);
        var entry = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("boom", entry.Error!.Message);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var provider = new ServiceCollection().AddSingleton<IStorageEventHandler<SampleEvent>>(new Cancelling()).BuildServiceProvider();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new InProcessStorageEventPublisher(provider, new CapturingLog()).PublishAsync(Event, CancellationToken.None));
    }

    [Fact]
    public async Task Publishing_without_handlers_does_nothing()
    {
        var provider = new ServiceCollection().BuildServiceProvider();

        await new InProcessStorageEventPublisher(provider, new CapturingLog()).PublishAsync(Event, CancellationToken.None);
    }
}

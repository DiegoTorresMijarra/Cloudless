using System.Reflection;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Ingest.Infrastructure.Events;

/// <summary>
/// In-process publisher of Ingest events (ingest.md 7.3): each registered <see cref="IIngestEventHandler{TEvent}"/> runs in turn after the
/// commit; a failing handler is logged and neither stops the others nor affects the use case. Cancellation is not swallowed.
/// </summary>
public sealed class InProcessIngestEventPublisher(IServiceProvider services, ILogger<InProcessIngestEventPublisher> logger) : IIngestEventPublisher
{
    public async Task PublishAsync(IIngestEvent @event, CancellationToken ct)
    {
        var eventType = @event.GetType();
        var handlerType = typeof(IIngestEventHandler<>).MakeGenericType(eventType);
        var method = handlerType.GetMethod(nameof(IIngestEventHandler<IIngestEvent>.HandleAsync))!;
        foreach (var handler in services.GetServices(handlerType))
        {
            try
            {
                await (Task)method.Invoke(handler, [@event, ct])!;
            }
            catch (TargetInvocationException e) when (e.InnerException is OperationCanceledException cancelled)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancelled).Throw();
            }
            catch (Exception e) when (Unwrap(e) is not OperationCanceledException)
            {
                logger.LogError(Unwrap(e), "Handler {Handler} failed for event {Event}", handler!.GetType().Name, eventType.Name);
            }
        }
    }

    private static Exception Unwrap(Exception e) => e is TargetInvocationException { InnerException: { } inner } ? inner : e;
}

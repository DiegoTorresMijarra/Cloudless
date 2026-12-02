using System.Reflection;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Identity.Infrastructure.Events;

/// <summary>
/// Publisher of Identity events in process (identity.md 7.1, Q36): the use case calls it after the commit; each registered
/// <see cref="IIdentityEventHandler{TEvent}"/> runs in turn; a failing handler is logged and neither stops the others nor affects the
/// use case. There is no outbox: if the process dies before the dispatch, the consumer's reconciliation repairs it. Issue 0048 builds on this.
/// </summary>
public sealed class InProcessIdentityEventPublisher(IServiceProvider services, ILogger<InProcessIdentityEventPublisher> logger) : IIdentityEventPublisher
{
    public async Task PublishAsync(IIdentityEvent @event, CancellationToken ct)
    {
        var eventType = @event.GetType();
        var handlerType = typeof(IIdentityEventHandler<>).MakeGenericType(eventType);
        var method = handlerType.GetMethod(nameof(IIdentityEventHandler<IIdentityEvent>.HandleAsync))!;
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
                var failure = Unwrap(e);
                logger.LogError(failure, "Handler {Handler} failed for event {Event}", handler!.GetType().Name, eventType.Name);
            }
        }
    }

    // A handler that throws before returning its Task surfaces wrapped by the reflection call.
    private static Exception Unwrap(Exception e) => e is TargetInvocationException { InnerException: { } inner } ? inner : e;
}

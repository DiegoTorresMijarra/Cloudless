using System.Reflection;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Authorization.Infrastructure.Events;

/// <summary>
/// In-process publisher of Authorization events (issue 0079), same behaviour as the Storage one: each registered
/// <see cref="IAuthorizationEventHandler{TEvent}"/> runs in turn; a failing handler is logged and neither stops the others nor affects
/// the use case. Cancellation is not swallowed.
/// </summary>
public sealed class InProcessAuthorizationEventPublisher(IServiceProvider services, ILogger<InProcessAuthorizationEventPublisher> logger) : IAuthorizationEventPublisher
{
    public async Task PublishAsync(IAuthorizationEvent @event, CancellationToken ct)
    {
        var eventType = @event.GetType();
        var handlerType = typeof(IAuthorizationEventHandler<>).MakeGenericType(eventType);
        var method = handlerType.GetMethod(nameof(IAuthorizationEventHandler<IAuthorizationEvent>.HandleAsync))!;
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

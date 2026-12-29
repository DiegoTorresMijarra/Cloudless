using System.Reflection;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Approvals.Infrastructure.Events;

/// <summary>
/// In-process publisher of Approvals events (approvals.md section 9.1): each registered
/// <see cref="IApprovalsEventHandler{TEvent}"/> runs in turn after the commit; a failing handler is logged and neither stops
/// the others nor affects the use case. Cancellation is not swallowed.
/// </summary>
public sealed class InProcessApprovalsEventPublisher(IServiceProvider services, ILogger<InProcessApprovalsEventPublisher> logger)
    : IApprovalsEventPublisher
{
    public async Task PublishAsync(IApprovalsEvent @event, CancellationToken ct)
    {
        var eventType = @event.GetType();
        var handlerType = typeof(IApprovalsEventHandler<>).MakeGenericType(eventType);
        var method = handlerType.GetMethod(nameof(IApprovalsEventHandler<IApprovalsEvent>.HandleAsync))!;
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

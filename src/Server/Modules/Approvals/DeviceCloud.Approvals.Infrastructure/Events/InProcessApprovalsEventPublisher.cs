using System.Reflection;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Approvals.Infrastructure.Events;

/// <summary>
/// In-process publisher of Approvals events (approvals.md section 9.1): each registered
/// <see cref="IApprovalsEventHandler{TEvent}"/> runs in turn after the commit; a failing handler is logged and neither stops
/// the others nor affects the use case. Only the
/// caller's cancellation is propagated; a handler's own (an internal timeout) is one more failure.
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
            catch (Exception e) when (ct.IsCancellationRequested && Unwrap(e) is OperationCanceledException)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(Unwrap(e)).Throw();
            }
            catch (Exception e)
            {
                logger.LogError(Unwrap(e), "Handler {Handler} failed for event {Event}", handler!.GetType().Name, eventType.Name);
            }
        }
    }

    private static Exception Unwrap(Exception e) => e is TargetInvocationException { InnerException: { } inner } ? inner : e;
}

using System.Reflection;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Backup.Infrastructure.Events;

/// <summary>
/// In-process publisher of Backup events (backup.md section 8): each registered <see cref="IBackupEventHandler{TEvent}"/> runs in turn after
/// the commit; a failing handler is logged and neither stops the others nor affects the use case. Cancellation is not swallowed.
/// </summary>
public sealed class InProcessBackupEventPublisher(IServiceProvider services, ILogger<InProcessBackupEventPublisher> logger) : IBackupEventPublisher
{
    public async Task PublishAsync(IBackupEvent @event, CancellationToken ct)
    {
        var eventType = @event.GetType();
        var handlerType = typeof(IBackupEventHandler<>).MakeGenericType(eventType);
        var method = handlerType.GetMethod(nameof(IBackupEventHandler<IBackupEvent>.HandleAsync))!;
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

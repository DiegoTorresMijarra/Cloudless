using System.Reflection;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Settings.Infrastructure;

/// <summary>
/// In-process publisher of Settings events (settings.md 8): each registered <see cref="ISettingsEventHandler{TEvent}"/> runs in turn after
/// the commit; a failing handler is logged and neither stops the others nor affects the use case. Cancellation is not swallowed.
/// </summary>
public sealed class InProcessSettingsEventPublisher(IServiceProvider services, ILogger<InProcessSettingsEventPublisher> logger)
    : ISettingsEventPublisher
{
    public async Task PublishAsync(ISettingsEvent @event, CancellationToken ct)
    {
        var eventType = @event.GetType();
        var handlerType = typeof(ISettingsEventHandler<>).MakeGenericType(eventType);
        var method = handlerType.GetMethod(nameof(ISettingsEventHandler<ISettingsEvent>.HandleAsync))!;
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

using System.CommandLine;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class StopCommand
{
    // The background process cuts what it is doing after StopTimeout; this is the time it then has to close.
    private static readonly TimeSpan Closing = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    public static Command Create(CliContext context)
    {
        var command = new Command("stop", "Detiene el proceso en segundo plano de forma ordenada.");
        command.SetAction(async (parse, ct) =>
        {
            if (!await Session.CheckAsync(context, parse.GetValue<bool>("--allow-privileged"), ct))
                return CliExit.Usage;
            return await StopAsync(context, ct);
        });
        return command;
    }

    /// <summary>Asks the background process to end and waits until it has; also the first step of unlink.</summary>
    internal static async Task<int> StopAsync(CliContext context, CancellationToken ct, string args = "{}")
    {
        await using (var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct))
        {
            if (held is not null)
            {
                context.Out.WriteLine("El agente no está en marcha.");
                return CliExit.Ok;
            }
        }

        await using var state = await Session.TryOpenStateAsync(context, ct);
        if (state is null)
        {
            context.Error.WriteLine("Hay un agente en marcha y su estado todavía no está disponible; inténtalo en un momento.");
            return CliExit.Busy;
        }

        var asked = await Session.AddCommandAsync(context, state, LocalCommandKind.Stop, args, ct);
        Session.Signal(context);
        var limit = context.Options.StopTimeout + Closing;
        var started = context.Services.Time.GetTimestamp();
        while (context.Services.Time.GetElapsedTime(started) < limit)
        {
            await Task.Delay(Look, context.Services.Time, ct);
            await using var free = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
            if (free is not null)
            {
                context.Out.WriteLine("Agente detenido.");
                return CliExit.Ok;
            }
        }

        // Withdrawn: it must not stop the agent later, when nobody is waiting for it.
        if (await state.GetCommandAsync(asked.Id, ct) is { State: LocalCommandState.Queued } waiting)
            await state.UpdateCommandAsync(
                waiting with { State = LocalCommandState.Cancelled, UpdatedAt = context.Services.Time.GetUtcNow() }, ct);
        context.Error.WriteLine($"El agente no se ha detenido en {limit.TotalSeconds:0} s.");
        return CliExit.Busy;
    }
}

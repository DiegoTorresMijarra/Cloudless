using System.CommandLine;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class RunNowCommand
{
    public static Command Create(CliContext context)
    {
        var job = new Argument<string?>("job")
        {
            Description = "Nombre o identificador del Job; sin él, todos.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var wait = new Option<bool>("--wait") { Description = "Espera al informe de la Ejecución." };
        var command = new Command("run-now", "Lanza una copia sin esperar a la pauta ni a la red o la energía.") { job, wait };
        command.SetAction(async (parse, ct) =>
        {
            if (!await Session.CheckAsync(context, parse.GetValue<bool>("--allow-privileged"), ct))
                return CliExit.Usage;
            return await RunAsync(context, parse.GetValue(job), parse.GetValue(wait), ct);
        });
        return command;
    }

    private static async Task<int> RunAsync(CliContext context, string? job, bool wait, CancellationToken ct)
    {
        if (await Session.CredentialAsync(context, ct) is null)
            return Relink(context);

        await using var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        var alone = held is not null;
        if (alone)
        {
            // Creates or upgrades the state before reading it as a client.
            await using var owner = await context.Services.OpenState(ct);
        }

        await using var state = await Session.TryOpenStateAsync(context, ct);
        if (state is null)
        {
            context.Error.WriteLine("Ya hay un agente en marcha y su estado todavía no está disponible; inténtalo en un momento.");
            return CliExit.Busy;
        }

        if (await BlockedAsync(context, state, ct) is { } blocked)
            return blocked;

        var queued = await Session.AddCommandAsync(
            context, state, LocalCommandKind.RunNow, JsonSerializer.Serialize(new { job }, ProtocolJson.Options), ct);
        if (!alone && !wait)
        {
            context.Out.WriteLine("Copia pedida al agente en marcha.");
            return CliExit.Ok;
        }

        // Without a background process this one does its work, and starts nothing that has not been asked for.
        using var stop = new CancellationTokenSource();
        Task? agent = null;
        if (alone)
        {
            await held!.DisposeAsync();
            var options = context.Options with
            {
                AllowPrivileged = true,
                Scheduler = context.Options.Scheduler with { RequestedOnly = true },
            };
            agent = Task.Run(() => new BackgroundAgent(context.Services, options).RunAsync(stop.Token), CancellationToken.None);
        }

        try
        {
            return await FollowAsync(context, state, queued.Id, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelAsync(context, state, queued.Id);
            context.Error.WriteLine("Copia cancelada.");
            return CliExit.Interrupted;
        }
        finally
        {
            await stop.CancelAsync();
            if (agent is not null)
                await agent;
        }
    }

    private static async Task<int> FollowAsync(CliContext context, IAgentStateStore state, Guid id, CancellationToken ct)
    {
        string? shown = null;
        var told = false;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var command = await state.GetCommandAsync(id, ct)
                ?? throw new InvalidOperationException("La orden ha desaparecido del estado local.");
            if (command.ProgressJson is { } progress && progress != shown)
                context.Out.WriteLine($"Progreso: {Text.Clean(shown = progress)}");
            if (command.State is LocalCommandState.Succeeded or LocalCommandState.Failed or LocalCommandState.Cancelled)
                return await ReportAsync(context, state, command, ct);

            if (await BlockedAsync(context, state, ct) is { } blocked)
            {
                await CancelAsync(context, state, id);
                return blocked;
            }

            if (!told && waited.Elapsed > TimeSpan.FromSeconds(2) && (await state.GetJobCopiesAsync(ct)).Count == 0)
            {
                context.Out.WriteLine("Esperando la copia de los Jobs del servidor (Ctrl+C para cancelar)...");
                told = true;
            }

            await Task.Delay(200, ct);
        }
    }

    private static async Task<int> ReportAsync(CliContext context, IAgentStateStore state, LocalCommand command, CancellationToken ct)
    {
        var jobs = (await state.GetJobCopiesAsync(ct)).ToDictionary(
            c => c.JobId.ToString(), c => JsonDocument.Parse(c.Json).RootElement.GetProperty("name").GetString());
        if (command.ResultJson is { } json)
        {
            using var result = JsonDocument.Parse(json);
            if (result.RootElement.TryGetProperty("runs", out var runs))
            {
                foreach (var run in runs.EnumerateArray())
                {
                    var jobId = run.GetProperty("jobId").GetString()!;
                    var status = run.GetProperty("status").ToString();
                    var code = run.TryGetProperty("code", out var c) ? c.GetString() : null;
                    context.Out.WriteLine(
                        $"{Text.Clean(jobs.GetValueOrDefault(jobId) ?? jobId)}: {Spanish(status)}{(code is null ? "" : $" ({Text.Clean(code)})")}");
                }
            }
            else if (result.RootElement.TryGetProperty("code", out var code))
            {
                context.Error.WriteLine($"No se ha podido lanzar la copia ({Text.Clean(code.GetString())}).");
            }
        }

        return command.State == LocalCommandState.Succeeded ? CliExit.Ok : CliExit.Server;
    }

    private static string Spanish(string status) => status.ToLowerInvariant() switch
    {
        "completed" or "0" => "completada",
        "quotaexceeded" or "1" => "sin cuota",
        "rejected" or "2" => "rechazada",
        _ => Text.Clean(status),
    };

    // Revoked or too old: there is nothing to wait for.
    private static async Task<int?> BlockedAsync(CliContext context, IAgentStateStore state, CancellationToken ct)
    {
        if (await state.GetConfigAsync(AgentConfigKeys.CredentialState, ct) == "RelinkRequired")
            return Relink(context);
        if ((await state.GetStatusNotesAsync(ct)).FirstOrDefault(n => n.Key == "protocolUnsupported") is not { } note)
            return null;
        context.Error.WriteLine(Notes.Describe(note, []));
        return CliExit.ProtocolUnsupported;
    }

    private static int Relink(CliContext context)
    {
        context.Error.WriteLine("Este equipo está revocado o sin vincular: hay que vincular de nuevo con «devicecloud-agent link».");
        return CliExit.Relink;
    }

    private static async Task CancelAsync(CliContext context, IAgentStateStore state, Guid id)
    {
        if (await state.GetCommandAsync(id, CancellationToken.None) is not { } command
            || command.State is not (LocalCommandState.Queued or LocalCommandState.Running))
        {
            return;
        }

        await state.UpdateCommandAsync(
            command with { State = LocalCommandState.Cancelled, UpdatedAt = context.Services.Time.GetUtcNow() }, CancellationToken.None);
        Session.Signal(context);
        // The process that runs it closes the run here and in the server.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < TimeSpan.FromSeconds(10)
            && await state.GetConfigAsync($"commandJobs:{id}", CancellationToken.None) is not null)
        {
            await Task.Delay(200);
        }
    }
}

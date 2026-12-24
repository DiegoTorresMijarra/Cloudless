using System.CommandLine;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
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
        if (await Session.CredentialAsync(context, ct) is not { } credential)
            return Relink(context);

        await using var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        var alone = held is not null;
        if (alone)
        {
            // Creates or upgrades the state before reading it as a client.
            await using var owner = await context.Services.OpenState(ct);
            if (await ConnectAsync(context, credential, owner, ct) is { } refused)
                return refused;
        }

        await using var state = await Session.TryOpenStateAsync(context, ct);
        if (state is null)
        {
            context.Error.WriteLine("Ya hay un agente en marcha y su estado todavía no está disponible; inténtalo en un momento.");
            return CliExit.Busy;
        }

        // Without a background process, a note left by an older run says nothing: the poll above has just answered.
        if (!alone && await BlockedAsync(context, state, ct) is { } blocked)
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
        Task<BackgroundExit>? agent = null;
        if (alone)
        {
            await held!.DisposeAsync();
            var options = context.Options with
            {
                AllowPrivileged = true,
                Scheduler = context.Options.Scheduler with { RequestedOnly = true },
            };
            // Nothing is scanned by itself here: no folder is watched.
            var services = context.Services with { ChangeWatcher = null };
            agent = Task.Run(() => new BackgroundAgent(services, options).RunAsync(stop.Token), CancellationToken.None);
        }

        try
        {
            return await FollowAsync(context, state, credential, queued.Id, agent, ct);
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
            // A failure of the agent has been told while following the command.
            if (agent is not null)
                await Task.WhenAny(agent);
        }
    }

    // In the foreground there is nothing to wait for if the server does not answer now.
    private static async Task<int?> ConnectAsync(
        CliContext context, StoredCredential credential, IAgentStateStore state, CancellationToken ct)
    {
        if (await state.GetConfigAsync(AgentConfigKeys.CredentialState, ct) == "RelinkRequired")
            return Relink(context);
        PollResult result;
        try
        {
            // The port first: the channel keeps retrying a server that is not there.
            result = await ServerLink.ReachableAsync(credential.ServerUrls, ct)
                ? await ServerLink.PollJobsAsync(context, credential, state, ct)
                : PollResult.Unavailable;
        }
        catch (Exception e) when (ServerLink.IsCertificateError(e))
        {
            context.Error.WriteLine($"No se puede usar el certificado raíz guardado ({Text.Clean(e.Message)}). Vuelve a vincular el equipo.");
            return CliExit.Usage;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            context.Error.WriteLine("Copia cancelada.");
            return CliExit.Interrupted;
        }

        if (result == PollResult.Unavailable)
        {
            context.Error.WriteLine("No se puede conectar con el servidor; no se ha lanzado la copia.");
            return CliExit.Server;
        }

        return result is PollResult.RelinkRequired or PollResult.ProtocolUnsupported
            ? await BlockedAsync(context, state, ct) ?? Relink(context)
            : null;
    }

    private static async Task<int> FollowAsync(
        CliContext context, IAgentStateStore state, StoredCredential credential, Guid id, Task<BackgroundExit>? agent,
        CancellationToken ct)
    {
        var offline = false;
        var probe = TimeSpan.FromSeconds(3);
        string? shown = null;
        var told = false;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var look = TimeSpan.FromSeconds(1);
        while (true)
        {
            // Asked before reading the command, which may have been closed just before the agent ended.
            var gone = agent?.IsCompleted ?? false;
            if (agent is null && waited.Elapsed > look)
            {
                look = waited.Elapsed + TimeSpan.FromSeconds(1);
                gone = await NoProcessAsync(context, ct);
            }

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

            if (gone)
                return await AbandonedAsync(context, state, id, agent);

            if (!told && waited.Elapsed > TimeSpan.FromSeconds(2) && (await state.GetJobCopiesAsync(ct)).Count == 0)
            {
                context.Out.WriteLine("Esperando la copia de los Jobs del servidor (Ctrl+C para cancelar)...");
                told = true;
            }

            if (!offline && waited.Elapsed > probe)
            {
                probe = waited.Elapsed + TimeSpan.FromSeconds(5);
                offline = !await ServerLink.ReachableAsync(credential.ServerUrls, ct);
                if (offline)
                    context.Out.WriteLine("No se puede conectar con el servidor; se sigue esperando (Ctrl+C para cancelar).");
            }

            await Task.Delay(200, ct);
        }
    }

    private static async Task<bool> NoProcessAsync(CliContext context, CancellationToken ct)
    {
        await using var free = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        return free is not null;
    }

    // Whoever was carrying the command out has stopped: "stop", or a failure.
    private static async Task<int> AbandonedAsync(
        CliContext context, IAgentStateStore state, Guid id, Task<BackgroundExit>? agent)
    {
        if (agent is null)
        {
            // The next start of the background process takes it again.
            context.Error.WriteLine(
                "El agente en segundo plano se ha parado; la copia queda pendiente y seguirá cuando vuelva a arrancar.");
            return CliExit.Server;
        }

        // Nobody else is going to take it: the next process closes what it left open.
        await MarkCancelledAsync(context, state, id);
        var failure = agent.Exception?.GetBaseException().Message;
        context.Error.WriteLine(
            "El agente se ha detenido antes de terminar la copia; la copia se ha cancelado."
            + (failure is null ? "" : $" Motivo: {Text.Clean(SecretRedactor.Redact(failure))}"));
        return CliExit.Server;
    }

    private static async Task<int> ReportAsync(CliContext context, IAgentStateStore state, LocalCommand command, CancellationToken ct)
    {
        var jobs = (await state.GetJobCopiesAsync(ct)).ToDictionary(
            c => c.JobId.ToString(), NameOf);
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

    // An unreadable copy must not hide the report: the identifier is shown instead.
    private static string? NameOf(JobCopy copy)
    {
        try
        {
            using var json = JsonDocument.Parse(copy.Json);
            return json.RootElement.GetProperty("name").GetString();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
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

    private static async Task<bool> MarkCancelledAsync(CliContext context, IAgentStateStore state, Guid id)
    {
        if (await state.GetCommandAsync(id, CancellationToken.None) is not { } command
            || command.State is not (LocalCommandState.Queued or LocalCommandState.Running))
        {
            return false;
        }

        await state.UpdateCommandAsync(
            command with { State = LocalCommandState.Cancelled, UpdatedAt = context.Services.Time.GetUtcNow() }, CancellationToken.None);
        return true;
    }

    private static async Task CancelAsync(CliContext context, IAgentStateStore state, Guid id)
    {
        if (!await MarkCancelledAsync(context, state, id))
            return;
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

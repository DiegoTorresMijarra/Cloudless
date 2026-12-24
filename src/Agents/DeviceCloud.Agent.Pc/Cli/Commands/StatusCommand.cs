using System.CommandLine;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Commands;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class StatusCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record NoteInfo(string Key, string Severity, string Message, DateTimeOffset At);

    private sealed record StartupInfo(string Status, string? Mechanism, string? Warning);

    private sealed record Report(
        Guid? DeviceId, string? DeviceName, IReadOnlyList<string> Servers, string Credential, bool BackgroundRunning,
        bool ServerReachable, IReadOnlyList<JobStatusInfo> Jobs, IReadOnlyList<NoteInfo> Notes, string LogPath, StartupInfo Startup,
        IReadOnlyList<string> Warnings);

    public static Command Create(CliContext context)
    {
        var json = new Option<bool>("--json") { Description = "Salida en JSON." };
        var refresh = new Option<bool>("--refresh") { Description = "Pide antes los Jobs al servidor." };
        var command = new Command("status", "Muestra el estado del equipo, sus Jobs y sus avisos.") { json, refresh };
        command.SetAction(async (parse, ct) =>
        {
            if (!await Session.CheckAsync(context, parse.GetValue<bool>("--allow-privileged"), ct))
                return CliExit.Usage;

            List<string> warnings = [];
            StoredCredential? credential = null;
            var unreadable = false;
            try
            {
                credential = await Session.CredentialAsync(context, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                unreadable = true;
                warnings.Add($"No se puede leer la credencial guardada ({Text.Clean(e.Message)}). Vuelve a vincular el equipo con «link».");
            }

            bool running;
            try
            {
                await using (var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct))
                {
                    running = held is null;
                    if (held is not null && parse.GetValue(refresh) && credential is not null)
                        await RefreshAsync(context, credential, warnings, ct);
                }

                if (running && parse.GetValue(refresh))
                    await AskRefreshAsync(context, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return CliExit.Interrupted;
            }

            var report = await ReadAsync(context, credential, unreadable, running, warnings, ct);
            if (parse.GetValue(json))
                context.Out.WriteLine(JsonSerializer.Serialize(report, Json));
            else
                Write(context.Out, report);
            return CliExit.Ok;
        });
        return command;
    }

    private static async Task RefreshAsync(
        CliContext context, StoredCredential credential, List<string> warnings, CancellationToken ct)
    {
        try
        {
            await using var state = await context.Services.OpenState(ct);
            if (await ServerLink.PollJobsAsync(context, credential, state, ct) == PollResult.Unavailable)
                context.Error.WriteLine("No se han podido pedir los Jobs al servidor.");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            warnings.Add(ServerLink.IsCertificateError(e)
                ? "No se han pedido los Jobs: no se puede usar el certificado raíz guardado. Revincula con --ca-cert."
                : $"No se han podido pedir los Jobs al servidor ({Text.Clean(e.Message)}).");
        }
    }

    // The process that runs owns the credential: it is asked to poll, and waited for a bounded time.
    private static async Task AskRefreshAsync(CliContext context, CancellationToken ct)
    {
        const string Shown = " Se muestra la última copia local.";
        try
        {
            await using var state = await Session.TryOpenStateAsync(context, ct);
            if (state is null)
            {
                context.Error.WriteLine("No se puede pedir nada al agente en marcha." + Shown);
                return;
            }

            var order = await Session.AddCommandAsync(context, state, LocalCommandKind.Refresh, "{}", ct);
            var current = order;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(context.BackgroundAnswer);
            try
            {
                while (current.State is LocalCommandState.Queued or LocalCommandState.Running)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), limit.Token);
                    current = await state.GetCommandAsync(order.Id, limit.Token) ?? current;
                }
            }
            catch (OperationCanceledException)
            {
                await state.UpdateCommandAsync(
                    order with { State = LocalCommandState.Cancelled, UpdatedAt = context.Services.Time.GetUtcNow() },
                    CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                context.Error.WriteLine("El agente en marcha no ha respondido a tiempo." + Shown);
                return;
            }

            if (current.State == LocalCommandState.Failed)
                context.Error.WriteLine("El agente en marcha no ha podido pedir los Jobs al servidor." + Shown);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            context.Error.WriteLine($"No se puede pedir nada al agente en marcha ({Text.Clean(e.Message)})." + Shown);
        }
    }

    private static async Task<Report> ReadAsync(
        CliContext context, StoredCredential? credential, bool unreadable, bool running, List<string> warnings, CancellationToken ct)
    {
        IReadOnlyList<JobStatusInfo> jobs = [];
        IReadOnlyList<StatusNote> notes = [];
        string? deviceName = null;
        var credentialState = unreadable ? "unreadable" : credential is null ? "notLinked" : "linked";
        try
        {
            await using var state = await Session.TryOpenStateAsync(context, ct);
            if (state is not null)
            {
                jobs = await AgentStatus.JobsAsync(state, context.Options.Scheduler, context.Services.Time.GetUtcNow(), ct);
                notes = await state.GetStatusNotesAsync(ct);
                deviceName = await state.GetConfigAsync(AgentConfigKeys.DeviceName, ct);
                if (await state.GetConfigAsync(AgentConfigKeys.CredentialState, ct) == "RelinkRequired")
                    credentialState = "relinkRequired";
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            warnings.Add($"No se puede leer la base de estado ({Text.Clean(e.Message)}).");
        }

        var reachable = false;
        try
        {
            reachable = credential is not null && await ServerLink.ReachableAsync(credential.ServerUrls, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            warnings.Add($"La dirección guardada del servidor no es válida ({Text.Clean(e.Message)}).");
        }

        return new Report(
            credential?.DeviceId, deviceName, credential?.ServerUrls ?? [], credentialState, running, reachable, jobs,
            [.. notes.Select(n => new NoteInfo(n.Key, n.Severity.ToString(), Notes.Describe(n, jobs), n.At))],
            context.Services.Environment.Paths.Logs.ToString()!, await StartupAsync(context, ct), warnings);
    }

    private static async Task<StartupInfo> StartupAsync(CliContext context, CancellationToken ct)
    {
        const string Unavailable = "no disponible";
        if (context.Startup is not { } startup)
            return new StartupInfo(Unavailable, null, null);
        try
        {
            var found = await startup.GetStateAsync(ct);
            var status = found.Status switch
            {
                StartupRegistrationStatus.Registered => "activado",
                StartupRegistrationStatus.Unavailable => Unavailable,
                _ => "no activado",
            };
            var mechanism = found.Status == StartupRegistrationStatus.Registered ? context.StartupMechanism?.Invoke() : null;
            return new StartupInfo(status, mechanism, found.Warning);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return new StartupInfo(Unavailable, null, e.Message);
        }
    }

    private static void Write(TextWriter output, Report report)
    {
        output.WriteLine(report.DeviceId is { } id
            ? $"Equipo: {Text.Clean(report.DeviceName)} (Dispositivo {id})"
            : "Equipo sin vincular.");
        foreach (var server in report.Servers)
            output.WriteLine($"Servidor: {Text.Clean(server)}");
        if (report.Credential == "relinkRequired")
            output.WriteLine("Credencial: revocada o pendiente de revincular.");
        output.WriteLine($"Agente en segundo plano: {(report.BackgroundRunning ? "en marcha" : "parado")}");
        if (report.DeviceId is not null && !report.ServerReachable)
            output.WriteLine("Sin conexión con el servidor: se muestra la última copia local.");
        var how = report.Startup.Mechanism switch
        {
            "task" => " (tarea programada)",
            "run" => " (entrada Run del registro: no se reinicia sola si falla)",
            _ => "",
        };
        output.WriteLine($"Arranque automático: {report.Startup.Status}{how}");
        if (report.Startup.Warning is { } warning)
            output.WriteLine($"  {Text.Clean(warning)}");
        foreach (var job in report.Jobs)
        {
            output.WriteLine($"Job: {Text.Clean(job.Name)}{(job.Enabled ? "" : " (desactivado)")}");
            output.WriteLine($"  Pauta: {JobText.Schedule(job.Schedule)}");
            output.WriteLine($"  Próxima Ejecución: {Text.When(job.NextRun)}");
            output.WriteLine(job.LastRun is { } run
                ? $"  Última Ejecución: {Text.When(run.StartedAt)}, {JobText.Run(run)}"
                : "  Última Ejecución: ninguna");
            foreach (var source in job.Sources)
            {
                var found = source.Probe switch
                {
                    null => "sin revisar",
                    "Ok" => "correcta",
                    "NotFound" => "no existe",
                    "Unsupported" => "no admitida",
                    "Changed" => "ha cambiado",
                    "SuspiciousEmpty" => "vacía de forma sospechosa",
                    _ => "con errores",
                };
                output.WriteLine($"  Origen {Text.Clean(source.Name)} ({Text.Clean(source.Path)}): {found}; "
                    + $"próxima reconciliación: {Text.When(source.NextReconciliation)}");
            }
        }

        foreach (var warned in report.Warnings)
            output.WriteLine($"Aviso: {warned}");
        foreach (var note in report.Notes)
            output.WriteLine($"Aviso: {note.Message}");
        output.WriteLine($"Log: {Text.Clean(report.LogPath)}");
    }
}

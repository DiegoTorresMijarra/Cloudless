using System.CommandLine;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Commands;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class StatusCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record NoteInfo(string Key, string Severity, string Message, DateTimeOffset At);

    private sealed record Report(
        Guid? DeviceId, string? DeviceName, IReadOnlyList<string> Servers, string Credential, bool BackgroundRunning,
        bool ServerReachable, IReadOnlyList<JobStatusInfo> Jobs, IReadOnlyList<NoteInfo> Notes, string LogPath);

    public static Command Create(CliContext context)
    {
        var json = new Option<bool>("--json") { Description = "Salida en JSON." };
        var refresh = new Option<bool>("--refresh") { Description = "Pide antes los Jobs al servidor." };
        var command = new Command("status", "Muestra el estado del equipo, sus Jobs y sus avisos.") { json, refresh };
        command.SetAction(async (parse, ct) =>
        {
            if (!await Session.CheckAsync(context, parse.GetValue<bool>("--allow-privileged"), ct))
                return CliExit.Usage;

            var credential = await Session.CredentialAsync(context, ct);
            bool running;
            await using (var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct))
            {
                running = held is null;
                if (parse.GetValue(refresh))
                {
                    if (held is null)
                        context.Error.WriteLine("Hay un agente en marcha, que actualiza los Jobs por sí mismo: se muestra su copia.");
                    else if (credential is not null)
                        await RefreshAsync(context, credential, ct);
                }
            }

            var report = await ReadAsync(context, credential, running, ct);
            if (parse.GetValue(json))
                context.Out.WriteLine(JsonSerializer.Serialize(report, Json));
            else
                Write(context.Out, report);
            return CliExit.Ok;
        });
        return command;
    }

    private static async Task RefreshAsync(CliContext context, StoredCredential credential, CancellationToken ct)
    {
        await using var state = await context.Services.OpenState(ct);
        using var root = await ExtraRootAsync(context, credential, ct);
        using var channel = new DeviceCloudChannel(
            new DeviceCloudClientOptions(
                [.. credential.ServerUrls.Select(u => new Uri(u))], context.Options.Product, context.Options.Version,
                context.Options.Platform, context.Options.Architecture, root),
            new CredentialStoreSink(context.Services.Credentials, context.Services.Environment.MachineId), context.Services.Time, _ => { });
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var result = await new JobsPoller(
                new BackupProtocolClient(channel), state, context.Services.Time, context.Options.Scheduler, _ => { }).PollAsync(limit.Token);
            if (result == PollResult.Unavailable)
                context.Error.WriteLine("No se han podido pedir los Jobs al servidor.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            context.Error.WriteLine("No se han podido pedir los Jobs al servidor.");
        }
    }

    // Only the certificate whose fingerprint the credential holds is trusted.
    private static async Task<X509Certificate2?> ExtraRootAsync(CliContext context, StoredCredential credential, CancellationToken ct)
    {
        if (credential.CaCertificateSha256 is not { } expected || context.Services.ReadServerCa is not { } read)
            return null;
        var certificate = X509Certificate2.CreateFromPem(await read(ct));
        if (string.Equals(
            certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256),
            expected.Replace(":", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase))
        {
            return certificate;
        }

        certificate.Dispose();
        throw new InvalidDataException("El certificado raíz guardado no es el de la vinculación.");
    }

    private static async Task<Report> ReadAsync(CliContext context, StoredCredential? credential, bool running, CancellationToken ct)
    {
        await using var state = await Session.TryOpenStateAsync(context, ct);
        IReadOnlyList<JobStatusInfo> jobs = [];
        IReadOnlyList<StatusNote> notes = [];
        string? deviceName = null;
        var credentialState = credential is null ? "notLinked" : "linked";
        if (state is not null)
        {
            jobs = await AgentStatus.JobsAsync(state, context.Options.Scheduler, context.Services.Time.GetUtcNow(), ct);
            notes = await state.GetStatusNotesAsync(ct);
            deviceName = await state.GetConfigAsync(AgentConfigKeys.DeviceName, ct);
            if (await state.GetConfigAsync(AgentConfigKeys.CredentialState, ct) == "RelinkRequired")
                credentialState = "relinkRequired";
        }

        return new Report(
            credential?.DeviceId, deviceName, credential?.ServerUrls ?? [], credentialState, running,
            credential is not null && await ReachableAsync(credential.ServerUrls, ct), jobs,
            [.. notes.Select(n => new NoteInfo(n.Key, n.Severity.ToString(), Notes.Describe(n, jobs), n.At))],
            context.Services.Environment.Paths.Logs.ToString()!);
    }

    // Only a connection to the port: nothing is sent, so the credential is not touched.
    private static async Task<bool> ReachableAsync(IReadOnlyList<string> servers, CancellationToken ct)
    {
        foreach (var server in servers.Select(s => new Uri(s)))
        {
            using var socket = new TcpClient();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await socket.ConnectAsync(server.DnsSafeHost, server.Port, limit.Token);
                return true;
            }
            catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
            }
        }

        return false;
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
        foreach (var job in report.Jobs)
        {
            output.WriteLine($"Job: {Text.Clean(job.Name)}{(job.Enabled ? "" : " (desactivado)")}");
            output.WriteLine($"  Pauta: {Text.Clean(job.Schedule)}");
            output.WriteLine($"  Próxima Ejecución: {Text.When(job.NextRun)}");
            output.WriteLine(job.LastRun is { } run
                ? $"  Última Ejecución: {Text.When(run.StartedAt)}, {run.Phase} {Text.Clean(run.EndReason)}".TrimEnd()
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

        foreach (var note in report.Notes)
            output.WriteLine($"Aviso: {note.Message}");
        output.WriteLine($"Log: {Text.Clean(report.LogPath)}");
    }
}

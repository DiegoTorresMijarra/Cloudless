using System.CommandLine;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeviceCloud.Agent.Pc.Core.Commands;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class LinkCommand
{
    private const string LostAnswer =
        "Si el equipo aparece en la PWA, pulsa «Este equipo no llegó a conectarse» y revincúlalo con un código nuevo.";

    public static Command Create(CliContext context)
    {
        var url = new Argument<string>("url") { Description = "Dirección del servidor (https)." };
        var code = new Argument<string?>("código")
        {
            Description = "Código de vinculación. Mejor omitirlo: se pide sin mostrarlo y no queda en el historial.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var name = new Option<string?>("--name") { Description = "Nombre del equipo." };
        var alternatives = new Option<string[]>("--alt-url") { Description = "Otra dirección del mismo servidor; se puede repetir." };
        var caCert = new Option<string?>("--ca-cert") { Description = "Certificado raíz propio del servidor (PEM o DER)." };
        var command = new Command("link", "Vincula este equipo con un código de la PWA.") { url, code, name, alternatives, caCert };

        command.SetAction(async (parse, ct) =>
        {
            // Everything about the addresses is settled before anything is touched or sent.
            var servers = new List<Uri>();
            foreach (var text in (string[])[parse.GetValue(url)!, .. parse.GetValue(alternatives) ?? []])
            {
                if (!DeviceLink.IsSafeServer(text, out var server))
                {
                    context.Error.WriteLine(
                        "La dirección del servidor debe ser https (http solo para este mismo equipo), sin usuario ni fragmento.");
                    return CliExit.Usage;
                }

                servers.Add(server);
            }

            if (!await Session.CheckAsync(context, parse.GetValue<bool>("--allow-privileged"), ct))
                return CliExit.Usage;

            X509Certificate2? ca = null;
            if (parse.GetValue(caCert) is { } file)
            {
                try
                {
                    var bytes = await File.ReadAllBytesAsync(file, ct);
                    var pem = System.Text.Encoding.UTF8.GetString(bytes);
                    // DER is wrapped so that both forms are read the same way.
                    ca = X509Certificate2.CreateFromPem(
                        pem.Contains("-----BEGIN", StringComparison.Ordinal) ? pem : PemEncoding.WriteString("CERTIFICATE", bytes));
                }
                catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
                {
                    context.Error.WriteLine("No se puede leer un certificado en el fichero de --ca-cert.");
                    return CliExit.Usage;
                }
            }

            var typed = parse.GetValue(code);
            if (typed is null)
            {
                context.Error.Write("Código de vinculación: ");
                typed = await context.ReadSecret(ct);
                context.Error.WriteLine();
            }

            if (string.IsNullOrWhiteSpace(typed))
            {
                context.Error.WriteLine("No se ha escrito ningún código.");
                return CliExit.Usage;
            }

            var deviceName = parse.GetValue(name) ?? context.MachineName;
            var request = new LinkRequest(servers, typed.Trim(), deviceName, ca);
            await using var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
            return held is null ? await WithBackgroundAsync(context, request, ct) : await AloneAsync(context, request, ct);
        });
        return command;
    }

    private static async Task<int> AloneAsync(CliContext context, LinkRequest request, CancellationToken ct)
    {
        await using var state = await context.Services.OpenState(ct);
        var (exit, credential) = await ExchangeAsync(context, request, ct);
        if (credential is null)
            return exit;

        ForgetPendingUnlink(context);
        await DeviceLink.AdoptAsync(state, credential, request.DeviceName, context.Options.Platform, CancellationToken.None);
        using var root = request.ServerCa is null ? null : X509Certificate2.CreateFromPem(request.ServerCa.ExportCertificatePem());
        using var channel = new DeviceCloudChannel(
            new DeviceCloudClientOptions(
                request.Servers, context.Options.Product, context.Options.Version, context.Options.Platform, context.Options.Architecture,
                root),
            new Core.Background.CredentialStoreSink(context.Services.Credentials, credential.MachineId), context.Services.Time, _ => { });
        // The link is done: what follows only reads the Jobs, with the same limit as any other poll.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        PollResult poll;
        try
        {
            poll = await new JobsPoller(new BackupProtocolClient(channel), state, context.Services.Time, context.Options.Scheduler, _ => { })
                .PollAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            poll = PollResult.Unavailable;
        }

        if (poll == PollResult.ProtocolUnsupported)
            return await UnsupportedAsync(context, state, DateTimeOffset.MinValue, ct) ?? CliExit.ProtocolUnsupported;
        if (poll is PollResult.Updated or PollResult.NotModified)
            await ShowJobsAsync(context, state, ct);
        else
            context.Out.WriteLine("No se han podido consultar los Jobs todavía; el agente los pedirá al arrancar.");
        return CliExit.Ok;
    }

    private static async Task<int> WithBackgroundAsync(CliContext context, LinkRequest request, CancellationToken ct)
    {
        await using var state = await Session.TryOpenStateAsync(context, ct);
        // A background process takes this at once; another command line in the foreground never does.
        if (state is null || !await AnsweredAsync(context, state, ct))
        {
            context.Error.WriteLine("No se puede vincular: ya hay un agente en marcha. Espera a que termine la otra orden.");
            return CliExit.Busy;
        }

        var since = context.Services.Time.GetUtcNow();
        var (exit, credential) = await ExchangeAsync(context, request, ct);
        if (credential is null)
            return exit;

        ForgetPendingUnlink(context);
        // The background process only learns the Device from the credential: the rest is known here.
        await state.SetConfigAsync(new Dictionary<string, string?>
        {
            [AgentConfigKeys.DeviceName] = request.DeviceName,
            [AgentConfigKeys.Platform] = context.Options.Platform,
            [AgentConfigKeys.LinkedAt] = credential.IssuedAt.ToString("O"),
        }, CancellationToken.None);
        // Wakes the background process so that it connects with the new credential.
        await Session.AddCommandAsync(context, state, LocalCommandKind.Link, "{}", CancellationToken.None);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < context.BackgroundAnswer)
        {
            if (await state.GetConfigAsync(AgentConfigKeys.DeviceId, ct) == credential.DeviceId.ToString()
                && await state.GetConfigAsync(AgentConfigKeys.JobsETag, ct) is not null)
            {
                await ShowJobsAsync(context, state, ct);
                return CliExit.Ok;
            }

            if (await UnsupportedAsync(context, state, since, ct) is { } unsupported)
                return unsupported;

            await Task.Delay(200, ct);
        }

        context.Out.WriteLine("El agente en marcha recogerá los Jobs; consúltalos con «devicecloud-agent status».");
        return CliExit.Ok;
    }

    // The unlink that could not tell the server is of the previous link.
    private static void ForgetPendingUnlink(CliContext context) =>
        File.Delete(Path.Combine(context.Services.Environment.Paths.Config.Value, UnlinkCommand.PendingName));

    // Only a refusal noted from this link on: an older one says nothing about this server.
    private static async Task<int?> UnsupportedAsync(
        CliContext context, IAgentStateStore state, DateTimeOffset since, CancellationToken ct)
    {
        if ((await state.GetStatusNotesAsync(ct)).FirstOrDefault(n => n.Key == "protocolUnsupported" && n.At >= since) is not { } note)
            return null;
        context.Error.WriteLine($"El equipo ha quedado vinculado, pero no puede trabajar todavía. {Notes.Describe(note, [])}");
        return CliExit.ProtocolUnsupported;
    }

    private static async Task<bool> AnsweredAsync(CliContext context, IAgentStateStore state, CancellationToken ct)
    {
        var command = await Session.AddCommandAsync(context, state, LocalCommandKind.Link, "{}", ct);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < context.BackgroundAnswer)
        {
            if ((await state.GetCommandAsync(command.Id, ct))?.State == LocalCommandState.Succeeded)
                return true;
            await Task.Delay(100, ct);
        }

        await state.UpdateCommandAsync(
            command with { State = LocalCommandState.Cancelled, UpdatedAt = context.Services.Time.GetUtcNow() }, CancellationToken.None);
        return false;
    }

    private static async Task<(int Exit, StoredCredential? Credential)> ExchangeAsync(
        CliContext context, LinkRequest request, CancellationToken ct)
    {
        try
        {
            var credential = await DeviceLink.LinkAsync(context.Services, context.Options, request, context.SaveServerCa, ct);
            context.Out.WriteLine($"Equipo vinculado: {Text.Clean(request.DeviceName)} (Dispositivo {credential.DeviceId}).");
            return (CliExit.Ok, credential);
        }
        catch (ProtocolException e) when (e.Status == HttpStatusCode.UpgradeRequired)
        {
            var note = new StatusNote(
                "protocolUnsupported", StatusSeverity.Error, e.Problem?.GetRawText() ?? "{}", context.Services.Time.GetUtcNow());
            context.Error.WriteLine(Notes.Describe(note, []));
            return (CliExit.ProtocolUnsupported, null);
        }
        catch (CredentialNotSavedException e)
        {
            context.Error.WriteLine(
                $"El código ya se ha usado, pero no se ha podido guardar la credencial ({Text.Clean(e.Message)}). Corrige el problema, "
                + "genera otro código en la PWA y repite «devicecloud-agent link».");
            return (CliExit.Usage, null);
        }
        catch (ProtocolException e)
        {
            context.Error.WriteLine(e.Code == "invalid_grant"
                ? "El código no es válido o ha caducado (o ya se ha usado). Genera uno nuevo en la PWA (invalid_grant)."
                : $"El servidor ha rechazado la vinculación ({Text.Clean(e.Code)}).");
        }
        catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError)
        {
            context.Error.WriteLine(e.HttpRequestError == HttpRequestError.SecureConnectionError
                ? "No se puede establecer una conexión segura con el servidor: revisa su certificado o usa --ca-cert."
                : "No se puede conectar con el servidor. Revisa la dirección y la red.");
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or InvalidDataException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            context.Error.WriteLine($"No se ha recibido la respuesta del servidor. {LostAnswer}");
        }

        return (CliExit.Server, null);
    }

    private static async Task ShowJobsAsync(CliContext context, IAgentStateStore state, CancellationToken ct)
    {
        var jobs = await AgentStatus.JobsAsync(state, context.Options.Scheduler, context.Services.Time.GetUtcNow(), ct);
        context.Out.WriteLine(jobs.Count == 0 ? "No hay Jobs para este equipo todavía." : "Jobs:");
        foreach (var job in jobs)
            context.Out.WriteLine($"  {Text.Clean(job.Name)}{(job.Enabled ? "" : " (desactivado)")}");
    }
}

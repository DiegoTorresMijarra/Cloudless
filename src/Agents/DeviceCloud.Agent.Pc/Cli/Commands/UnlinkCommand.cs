using System.CommandLine;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

/// <summary>
/// Issue 0220. The background process is stopped first, so that only this one uses the credential. Order: server,
/// credential, local state; a cut at any point is finished by repeating the order.
/// </summary>
internal static class UnlinkCommand
{
    // Written before asking the server: a later refusal of the session then means that the server already did it.
    internal const string PendingName = "unlink.pending";
    private const string Revoke = "revoke";

    public static Command Create(CliContext context)
    {
        var revoke = new Option<bool>("--revoke") { Description = "Además, revoca el Dispositivo en el servidor." };
        var localOnly = new Option<bool>("--local-only")
        {
            Description = "No llama al servidor: borra solo lo de este equipo. En la web el Dispositivo sigue activo.",
        };
        var startup = new Option<bool>("--disable-startup") { Description = "Quita además el arranque automático." };
        var command = new Command(
            "unlink",
            "Desvincula este equipo y borra la credencial y el estado. No elimina el Dispositivo: usa --revoke o la web.")
        {
            revoke, localOnly, startup,
        };
        command.SetAction((result, ct) =>
            RunAsync(context, result.GetValue(revoke), result.GetValue(localOnly), result.GetValue(startup),
                result.GetValue<bool>("--allow-privileged"), ct));
        return command;
    }

    private static async Task<int> RunAsync(
        CliContext context, bool revoke, bool localOnly, bool disableStartup, bool allowPrivileged, CancellationToken ct)
    {
        if (revoke && localOnly)
        {
            context.Error.WriteLine("--revoke necesita hablar con el servidor: no se puede usar con --local-only.");
            return CliExit.Usage;
        }

        if (!await Session.CheckAsync(context, allowPrivileged, ct))
            return CliExit.Usage;

        var paths = context.Services.Environment.Paths;
        var pending = Path.Combine(paths.Config.Value, PendingName);
        StoredCredential? credential = null;
        var damaged = false;
        try
        {
            credential = await Session.LoadCredentialAsync(context, ct);
        }
        catch (DamagedCredentialException) when (localOnly)
        {
            // It is going to be deleted anyway, and the server is not asked.
            damaged = true;
        }

        // Nothing is stopped or changed when the server cannot even be reached.
        if (!localOnly && credential is not null && !await ServerLink.ReachableAsync(credential.ServerUrls, ct))
            return NoServer(context);

        var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        if (held is null)
        {
            var stopped = await StopCommand.StopAsync(context, ct, Foreground.StopToUnlink);
            if (stopped != CliExit.Ok)
                return stopped;
            held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
            if (held is null)
            {
                context.Error.WriteLine("El agente ha vuelto a arrancar. Repite la orden.");
                return CliExit.Busy;
            }
        }

        await using (held)
        {
            // Read again: the stopped process may have renewed it.
            credential = damaged ? null : await Session.LoadCredentialAsync(context, ct);
            if (!localOnly && credential is not null)
            {
                var exit = await TellServerAsync(context, credential, revoke, pending, ct);
                if (exit != CliExit.Ok)
                {
                    context.Error.WriteLine("No se ha borrado nada. Si el agente estaba en marcha, ahora está parado.");
                    return exit;
                }
            }

            await context.Services.Credentials.DeleteAsync(ct);
            var left = AgentData.Delete(paths);
            // On Windows a command that was waiting may still have the database open for a moment.
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (left.Count > 0 && waited.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(200, ct);
                left = AgentData.Delete(paths);
            }

            if (left.Count > 0)
            {
                context.Error.WriteLine($"No se han podido borrar: {string.Join(", ", left)}. Repite la orden.");
                return CliExit.Usage;
            }

            File.Delete(pending);
        }

        AgentData.DeleteEmptyFolders(paths);
        if (disableStartup && context.Startup is { } startup)
            await startup.UnregisterAsync(ct);

        context.Out.WriteLine("Equipo desvinculado. Se han borrado la credencial y el estado local.");
        context.Out.WriteLine("Tus ficheros no se han tocado.");
        if (localOnly && (credential is not null || damaged))
            context.Out.WriteLine("Aviso: no se ha avisado al servidor: en la web el Dispositivo seguirá activo. Revócalo o elimínalo allí.");
        else if (credential is not null && !revoke)
            context.Out.WriteLine("El Dispositivo sigue en la web, pendiente de volver a vincularse.");
        return CliExit.Ok;
    }

    private static int NoServer(CliContext context)
    {
        context.Error.WriteLine(
            "No se ha podido hablar con el servidor. Vuelve a intentarlo, o usa «unlink --local-only» para borrar solo lo de este equipo.");
        return CliExit.Server;
    }

    private static async Task<int> TellServerAsync(
        CliContext context, StoredCredential credential, bool revoke, string pending, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var previous = File.Exists(pending) ? await File.ReadAllTextAsync(pending, ct) : null;
        try
        {
            using var channel = await ServerLink.OpenAsync(context, credential, limit.Token);
            try
            {
                await channel.Session.GetAccessTokenAsync(limit.Token);
                await CancelRunsAsync(context, channel, limit.Token);
            }
            catch (ProtocolException e) when (SessionRefused(e))
            {
                if (previous is null)
                {
                    context.Error.WriteLine(
                        "El servidor ya no acepta la sesión de este equipo (revocado o por volver a vincular). "
                        + "Para borrar lo de este equipo usa «unlink --local-only».");
                    return CliExit.Relink;
                }

                if (revoke && previous != Revoke)
                    context.Error.WriteLine("Aviso: ya estaba desvinculado y no se puede revocar desde aquí: hazlo en la web.");
                return CliExit.Ok;
            }

            File.Delete(pending);
            await File.WriteAllTextAsync(pending, revoke ? Revoke : "keep", ct);
            // Not retried on its own: a lost answer is settled when the order is repeated.
            await channel.Session.UnlinkAsync(revoke, limit.Token);
            return CliExit.Ok;
        }
        catch (ProtocolException e)
        {
            context.Error.WriteLine($"El servidor ha respondido con un error ({e.Code}). Repite la orden más tarde.");
            return (int)e.Status == 426 ? CliExit.ProtocolUnsupported : CliExit.Server;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException
            && !ct.IsCancellationRequested)
        {
            NoServer(context);
            return CliExit.Server;
        }
    }

    private static bool SessionRefused(ProtocolException e) =>
        (int)e.Status == 401 || e.Code is "invalid_grant" or "device_not_active";

    // The Runs that the stopped process left open end in the server as stopped by the user.
    private static async Task CancelRunsAsync(CliContext context, DeviceCloudChannel channel, CancellationToken ct)
    {
        await using var state = await Session.TryOpenStateAsync(context, ct);
        if (state is null)
            return;
        var client = new BackupProtocolClient(channel);
        foreach (var run in await state.GetUnfinishedRunsAsync(ct))
        {
            if (run.ServerRunId is not { } id)
                continue;
            try
            {
                await client.CancelAsync(id, new CancelRunRequest(false, "user_stopped"), ct);
            }
            catch (ProtocolException e) when ((int)e.Status is >= 400 and < 500 and not 401 and not 429)
            {
                // It is not there any more, or it had already ended.
            }
        }
    }
}

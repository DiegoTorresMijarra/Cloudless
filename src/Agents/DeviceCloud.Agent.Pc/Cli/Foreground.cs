using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>What the orders that do the work of the agent themselves check first: the server and the state of the device.</summary>
internal static class Foreground
{
    /// <summary>The arguments of the stop order that unlink leaves, for whoever is waiting for the agent.</summary>
    public const string StopToUnlink = """{"reason":"unlink"}""";

    /// <summary>
    /// Whether the agent that served an order asked at <paramref name="asked"/> was told to go; if so, the command
    /// that waits for it does not take its place.
    /// </summary>
    public static async Task<Dismissal> DismissedAsync(
        CliContext context, IAgentStateStore state, DateTimeOffset asked, CancellationToken ct)
    {
        if (await Session.CredentialAsync(context, ct) is null)
            return Dismissal.Unlinked;

        var dismissal = Dismissal.None;
        foreach (var status in (LocalCommandState[])[LocalCommandState.Queued, LocalCommandState.Running, LocalCommandState.Succeeded])
        {
            foreach (var stop in await state.GetCommandsAsync(status, ct))
            {
                if (stop.Kind != LocalCommandKind.Stop || stop.CreatedAt < asked)
                    continue;
                if (stop.ArgsJson == StopToUnlink)
                    return Dismissal.Unlinked;
                dismissal = Dismissal.Stopped;
            }
        }

        return dismissal;
    }

    // In the foreground there is nothing to wait for if the server does not answer now.
    public static async Task<int?> ConnectAsync(
        CliContext context, StoredCredential credential, IAgentStateStore state, string notDone, string cancelled, CancellationToken ct)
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
            context.Error.WriteLine(cancelled);
            return CliExit.Interrupted;
        }

        if (result == PollResult.Unavailable)
        {
            context.Error.WriteLine($"No se puede conectar con el servidor. {notDone}");
            return CliExit.Server;
        }

        return result is PollResult.RelinkRequired or PollResult.ProtocolUnsupported
            ? await BlockedAsync(context, state, ct) ?? Relink(context)
            : null;
    }

    // Revoked or too old: there is nothing to wait for.
    public static async Task<int?> BlockedAsync(CliContext context, IAgentStateStore state, CancellationToken ct)
    {
        if (await state.GetConfigAsync(AgentConfigKeys.CredentialState, ct) == "RelinkRequired")
            return Relink(context);
        if ((await state.GetStatusNotesAsync(ct)).FirstOrDefault(n => n.Key == "protocolUnsupported") is not { } note)
            return null;
        context.Error.WriteLine(Notes.Describe(note, []));
        return CliExit.ProtocolUnsupported;
    }

    public static int Relink(CliContext context)
    {
        context.Error.WriteLine("Este equipo está revocado o sin vincular: hay que vincular de nuevo con «devicecloud-agent link».");
        return CliExit.Relink;
    }
}

internal enum Dismissal
{
    None,
    Stopped,
    Unlinked,
}

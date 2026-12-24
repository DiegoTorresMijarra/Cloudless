using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>What the orders share.</summary>
internal static class Session
{
    /// <summary>The startup checks of the agent, also for the command line; false when they refuse.</summary>
    public static async Task<bool> CheckAsync(CliContext context, bool allowPrivileged, CancellationToken ct)
    {
        var options = context.Options with { AllowPrivileged = context.Options.AllowPrivileged || allowPrivileged };
        if (await AgentStartupChecks.RefusalAsync(context.Services, options, context.Error.WriteLine, ct) is not { } refusal)
            return true;
        context.Error.WriteLine(refusal);
        return false;
    }

    /// <summary>The state as a client; null when no process has created it yet.</summary>
    public static async Task<IAgentStateStore?> TryOpenStateAsync(CliContext context, CancellationToken ct)
    {
        try
        {
            return await context.OpenClientState(ct);
        }
        catch (Exception e) when (e.GetType().Name is "AgentStateUnavailableException" or "DirectoryNotFoundException" or "FileNotFoundException")
        {
            return null;
        }
    }

    public static void Signal(CliContext context) =>
        File.WriteAllText(Path.Combine(context.Services.Environment.Paths.State.Value, CommandSignal.FileName), Guid.NewGuid().ToString());

    public static async Task<LocalCommand> AddCommandAsync(
        CliContext context, IAgentStateStore state, LocalCommandKind kind, string args, CancellationToken ct)
    {
        var now = context.Services.Time.GetUtcNow();
        var command = new LocalCommand(Guid.NewGuid(), kind, args, LocalCommandState.Queued, null, null, now, now, Environment.ProcessId);
        await state.AddCommandAsync(command, ct);
        Signal(context);
        return command;
    }

    /// <summary>The credential of this machine, or null when the device has to be linked (again).</summary>
    public static async Task<StoredCredential?> CredentialAsync(CliContext context, CancellationToken ct) =>
        await LoadCredentialAsync(context, ct) is { } stored && stored.MachineId == context.Services.Environment.MachineId
            ? stored
            : null;

    /// <summary>What is stored, from whatever machine.</summary>
    public static async Task<StoredCredential?> LoadCredentialAsync(CliContext context, CancellationToken ct)
    {
        try
        {
            return await context.Services.Credentials.LoadAsync(ct);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or CryptographicException)
        {
            throw new DamagedCredentialException(e);
        }
    }
}

internal sealed class DamagedCredentialException(Exception inner) : Exception("The stored credential cannot be read.", inner);

using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>Shared by the background process and the command line.</summary>
public static class AgentStartupChecks
{
    /// <summary>The startup checks of agente-pc.md 3.1: nothing is written and nothing is sent when one fails.</summary>
    public static async Task<string?> RefusalAsync(
        BackgroundAgentServices services, BackgroundAgentOptions options, Action<string> log, CancellationToken ct)
    {
        if (services.Environment.IsPrivilegedUser && !options.AllowPrivileged)
            return "El agente no se ejecuta como administrador (root o SYSTEM). Si es lo que quieres, usa --allow-privileged.";

        foreach (var folder in (ICredentialStore[])[services.Credentials, services.StateFolder])
        {
            var health = await folder.CheckAsync(ct);
            if (health.Status == CredentialStoreStatus.Secure)
                continue;
            // A second look tells whether the first one could repair it.
            var again = await folder.CheckAsync(ct);
            if (again.Status != CredentialStoreStatus.Secure)
                return $"Carpeta del agente insegura y no se puede corregir ({again.Issue}): {again.Path}";
            log($"Se han corregido los permisos de una carpeta del agente ({health.Issue}): {health.Path}");
        }

        foreach (var folder in (LocalPath[])[services.Environment.Paths.State, services.Environment.Paths.Config])
        {
            if ((await VolumeOfNearestAsync(services, folder, ct)).IsNetwork)
                return $"La carpeta del agente está en una unidad de red, que no se admite: {folder}";
        }

        return null;
    }

    // The folders of the agent may not have been created yet: the volume is that of the nearest one that exists.
    private static async Task<VolumeInfo> VolumeOfNearestAsync(
        BackgroundAgentServices services, LocalPath folder, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                return await services.VolumeOf(folder, ct);
            }
            catch (IOException) when (folder.Parent is { } parent)
            {
                folder = parent;
            }
        }
    }
}

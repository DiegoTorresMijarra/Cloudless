using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Commands;

public static class DeviceAdoption
{
    /// <summary>
    /// A link as another Device starts without index or baseline (Q34). Only local state is dropped: nothing is deleted in the server.
    /// </summary>
    public static async Task ForgetOtherDeviceAsync(IAgentStateStore state, Guid deviceId, Action<string> log, CancellationToken ct)
    {
        if (await state.GetConfigAsync(AgentConfigKeys.DeviceId, ct) is not { } previous || previous == deviceId.ToString())
            return;
        log("El equipo se ha vinculado como otro Dispositivo: se descarta el estado local y se empieza sin línea base.");
        await state.ForgetDeviceAsync(ct);
    }
}

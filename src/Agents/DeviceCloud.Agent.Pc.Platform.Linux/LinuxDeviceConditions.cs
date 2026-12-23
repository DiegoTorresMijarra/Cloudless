using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>The real conditions are the business of 0218; until then nothing is claimed.</summary>
public sealed class LinuxDeviceConditions : IDeviceConditions
{
    public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct) => Unknown(ct);

    public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct) => Unknown(ct);

    private static Task<ConditionState> Unknown(CancellationToken ct) => ct.IsCancellationRequested
        ? Task.FromCanceled<ConditionState>(ct)
        : Task.FromResult(ConditionState.Unknown);
}

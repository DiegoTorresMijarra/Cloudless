using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Connection cost and power source as Windows reports them.</summary>
public sealed class WindowsDeviceConditions : IDeviceConditions
{
    public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct) => throw new NotImplementedException();

    public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct) => throw new NotImplementedException();
}

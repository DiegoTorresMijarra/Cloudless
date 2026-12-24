using DeviceCloud.Agent.Pc.Core.Platform;
using global::Windows.Networking.Connectivity;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Connection cost and power source as Windows reports them.</summary>
public sealed class WindowsDeviceConditions : IDeviceConditions
{
    public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int? cost = null;
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            cost = (int?)profile?.GetConnectionCost().NetworkCostType;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // WinRT has no exception type of its own: without an answer there is no data.
        }

        return Task.FromResult(WindowsConditions.Unmetered(cost));
    }

    public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(
            Native.GetSystemPowerStatus(out var status)
                ? WindowsConditions.ExternalPower(status.AcLineStatus)
                : ConditionState.Unknown);
    }
}

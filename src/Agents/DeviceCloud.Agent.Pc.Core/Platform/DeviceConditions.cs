namespace DeviceCloud.Agent.Pc.Core.Platform;

public interface IDeviceConditions
{
    Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct);

    Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct);
}

public enum ConditionState
{
    Met,
    NotMet,
    Unknown,
}

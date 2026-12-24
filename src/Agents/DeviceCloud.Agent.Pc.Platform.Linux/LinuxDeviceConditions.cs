using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Where the adapter reads power and network from; tests point these elsewhere.</summary>
public sealed class LinuxDeviceConditionsOptions
{
    public string PowerSupplyPath { get; init; } = "/sys/class/power_supply";

    /// <summary>Read for <c>PATH</c>, where <c>nmcli</c> is looked up.</summary>
    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    public TimeSpan NmcliTimeout { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>Power and network conditions of Linux (agente-pc.md 2.4).</summary>
public sealed class LinuxDeviceConditions(LinuxDeviceConditionsOptions? options = null) : IDeviceConditions
{
    private readonly LinuxDeviceConditionsOptions _options = options ?? new();

    public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct) => Unknown(ct);

    public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct) => Unknown(ct);

    private static Task<ConditionState> Unknown(CancellationToken ct) =>
        ct.IsCancellationRequested ? Task.FromCanceled<ConditionState>(ct) : Task.FromResult(ConditionState.Unknown);
}

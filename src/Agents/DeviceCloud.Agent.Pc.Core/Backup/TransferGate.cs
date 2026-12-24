using System.Globalization;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// What every byte of a run goes through: the conditions of its job (agente-pc.md 4.10), which a manual run ignores
/// (N14), and the bandwidth limit of the device. Both are read again every <c>recheck</c>.
/// </summary>
internal sealed class TransferGate(
    BandwidthLimiter limiter,
    IDeviceConditions conditions,
    IAgentStateStore state,
    TimeProvider time,
    TimeSpan recheck,
    AgentJob job,
    RunTrigger trigger) : IBandwidthLimiter, IDisposable
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private DateTimeOffset? _checkedAt;
    private bool _rateApplied;

    /// <summary>Bytes per second; null without limit.</summary>
    public long? Rate { get; private set; }

    public async ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        await PassAsync(ct);
        await limiter.WaitAsync(bytes, ct);
    }

    /// <summary>Returns when the run may send.</summary>
    public async Task PassAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (_checkedAt is { } at && time.GetUtcNow() - at < recheck)
                return;

            while (true)
            {
                await ApplyRateAsync(ct);
                if (trigger == RunTrigger.Manual || job.RunRequested || await AreMetAsync(ct))
                    break;
                await Task.Delay(recheck, time, ct);
            }

            _checkedAt = time.GetUtcNow();
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>A condition that cannot be known does not stop the run.</summary>
    private async Task<bool> AreMetAsync(CancellationToken ct) =>
        (!job.Schedule.WifiOnly || await conditions.IsOnUnmeteredNetworkAsync(ct) != ConditionState.NotMet)
        && (!job.Schedule.ChargingOnly || await conditions.IsOnExternalPowerAsync(ct) != ConditionState.NotMet);

    private async Task ApplyRateAsync(CancellationToken ct)
    {
        var text = await state.GetConfigAsync(AgentConfigKeys.UploadBandwidthLimitBytesPerSecond, ct);
        long? rate = long.TryParse(text, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : null;

        // Setting the rate restarts the burst, so only a change is applied.
        if (_rateApplied && rate == Rate)
            return;
        limiter.SetRate(rate);
        Rate = rate;
        _rateApplied = true;
    }

    public void Dispose() => _turn.Dispose();
}

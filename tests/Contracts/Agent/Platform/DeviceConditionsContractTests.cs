using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface IDeviceConditionsHarness : IAsyncDisposable
{
    IDeviceConditions Conditions { get; }
}

public abstract class DeviceConditionsContractTests : ContractSuite<IDeviceConditionsHarness>
{
    [Fact]
    public async Task Both_conditions_give_a_defined_state()
    {
        Assert.True(Enum.IsDefined(await Harness.Conditions.IsOnUnmeteredNetworkAsync(Ct)));
        Assert.True(Enum.IsDefined(await Harness.Conditions.IsOnExternalPowerAsync(Ct)));
    }

    [Fact]
    public async Task A_cancelled_query_is_cancelled()
    {
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Harness.Conditions.IsOnUnmeteredNetworkAsync(cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Harness.Conditions.IsOnExternalPowerAsync(cancelled));
    }
}

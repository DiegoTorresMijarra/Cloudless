using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface IProcessEnvironmentHarness : IAsyncDisposable
{
    /// <summary>A new environment of the same user, as a second process sees it.</summary>
    IProcessEnvironment Open();
}

public abstract class ProcessEnvironmentContractTests : ContractSuite<IProcessEnvironmentHarness>
{
    [Fact]
    public void The_machine_id_is_stable()
    {
        var id = Harness.Open().MachineId;

        Assert.NotEmpty(id);
        Assert.Equal(id, Harness.Open().MachineId);
    }

    [Fact]
    public async Task The_instance_lock_is_exclusive_until_released()
    {
        var first = await Harness.Open().TryAcquireInstanceLockAsync(Ct);
        Assert.NotNull(first);

        Assert.Null(await Harness.Open().TryAcquireInstanceLockAsync(Ct));

        await first.DisposeAsync();
        await using var again = await Harness.Open().TryAcquireInstanceLockAsync(Ct);
        Assert.NotNull(again);
    }

    [Fact]
    public void The_agent_folders_are_given()
    {
        var paths = Harness.Open().Paths;

        Assert.All(new[] { paths.State, paths.Config, paths.Logs, paths.Binaries }, p => Assert.NotEmpty(p.Value));
    }

    [Fact]
    public void Low_priority_can_be_entered_twice()
    {
        var environment = Harness.Open();

        environment.EnterLowPriority();
        environment.EnterLowPriority();
    }
}

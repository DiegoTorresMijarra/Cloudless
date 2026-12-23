using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface IStartupRegistrationHarness : IAsyncDisposable
{
    IStartupRegistration Registration { get; }

    LocalPath Executable(string name);
}

public abstract class StartupRegistrationContractTests : ContractSuite<IStartupRegistrationHarness>
{
    [Fact]
    public async Task It_starts_unregistered()
    {
        Assert.Equal(new StartupRegistrationState(StartupRegistrationStatus.NotRegistered), await Harness.Registration.GetStateAsync(Ct));
    }

    [Fact]
    public async Task Register_is_idempotent_and_the_last_executable_wins()
    {
        await Harness.Registration.RegisterAsync(Harness.Executable("old"), Ct);
        await Harness.Registration.RegisterAsync(Harness.Executable("new"), Ct);

        Assert.Equal(
            new StartupRegistrationState(StartupRegistrationStatus.Registered, Harness.Executable("new")),
            await Harness.Registration.GetStateAsync(Ct));
    }

    [Fact]
    public async Task Unregister_is_idempotent()
    {
        await Harness.Registration.RegisterAsync(Harness.Executable("agent"), Ct);
        await Harness.Registration.UnregisterAsync(Ct);
        await Harness.Registration.UnregisterAsync(Ct);

        Assert.Equal(new StartupRegistrationState(StartupRegistrationStatus.NotRegistered), await Harness.Registration.GetStateAsync(Ct));
    }
}

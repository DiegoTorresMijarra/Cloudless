using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Windows;
using DeviceCloud.Contract.Tests.Agent.Platform;
using Microsoft.Win32;

namespace DeviceCloud.Contract.Tests.Agent.Windows;

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsCredentialStoreContractTests : CredentialStoreContractTests
{
    protected override Task<ICredentialStoreHarness> CreateHarnessAsync() =>
        Task.FromResult<ICredentialStoreHarness>(new WindowsHarness());

    private sealed class WindowsHarness : ICredentialStoreHarness
    {
        private readonly WindowsSandbox _sandbox = new();

        private string Folder => Path.Combine(_sandbox.Work, "agent");

        public ICredentialStore OpenStore() => new WindowsCredentialStore(new LocalPath(Folder));

        // *S-1-5-32-545 is Users, whose name is localized.
        public void MakeReadableByOthers() => WindowsSandbox.Run("icacls.exe", Folder, "/grant", "*S-1-5-32-545:(OI)(CI)R");

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsDeviceConditionsContractTests : DeviceConditionsContractTests
{
    protected override Task<IDeviceConditionsHarness> CreateHarnessAsync() =>
        Task.FromResult<IDeviceConditionsHarness>(new WindowsHarness());

    private sealed class WindowsHarness : IDeviceConditionsHarness
    {
        public IDeviceConditions Conditions { get; } = new WindowsDeviceConditions();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsProcessEnvironmentContractTests : ProcessEnvironmentContractTests
{
    protected override Task<IProcessEnvironmentHarness> CreateHarnessAsync() =>
        Task.FromResult<IProcessEnvironmentHarness>(new WindowsHarness());

    private sealed class WindowsHarness : IProcessEnvironmentHarness
    {
        private readonly WindowsSandbox _sandbox = new();

        public IProcessEnvironment Open() =>
            new WindowsProcessEnvironment(new WindowsEnvironmentOptions { LocalAppData = _sandbox.Work });

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>A task and a <c>Run</c> key of its own, so that the tests never touch a real installation.</summary>
[SupportedOSPlatform("windows")]
internal sealed class StartupSandbox : IDisposable
{
    private readonly string _key = $@"Software\DeviceCloud.Tests\{Guid.NewGuid():N}";

    public StartupSandbox()
    {
        Options = new WindowsStartupOptions { TaskName = $"DeviceCloud Agent test {Guid.NewGuid():N}", RunKey = _key };
        Registration = new WindowsStartupRegistration(Options);
    }

    public WindowsStartupOptions Options { get; }

    public WindowsStartupRegistration Registration { get; }

    public static LocalPath Executable(string name) => new($@"C:\Program Files\DeviceCloud test\{name}.exe");

    public string? RunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_key);
        return key?.GetValue(Options.TaskName) as string;
    }

    public void Dispose()
    {
        Registration.DenyScheduledTask = false;
        try
        {
            Registration.UnregisterAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        }
    }
}

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsStartupRegistrationContractTests : StartupRegistrationContractTests
{
    protected override Task<IStartupRegistrationHarness> CreateHarnessAsync() =>
        Task.FromResult<IStartupRegistrationHarness>(new WindowsHarness());

    private sealed class WindowsHarness : IStartupRegistrationHarness
    {
        private readonly StartupSandbox _sandbox = new();

        public IStartupRegistration Registration => _sandbox.Registration;

        public LocalPath Executable(string name) => StartupSandbox.Executable(name);

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsTrashBinContractTests : TrashBinContractTests
{
    protected override Task<ITrashBinHarness> CreateHarnessAsync() => Task.FromResult<ITrashBinHarness>(new WindowsHarness());

    private sealed class WindowsHarness : ITrashBinHarness
    {
        private readonly WindowsSandbox _sandbox = new();

        public ITrashBin Trash { get; } = new WindowsTrashBin();

        public LocalPath CreateFile(string name)
        {
            var path = Path.Combine(_sandbox.Work, name);
            File.WriteAllText(path, "content");
            return new LocalPath(path);
        }

        public bool Exists(LocalPath path) => File.Exists(path.Value);

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

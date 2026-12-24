using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Windows;
using DeviceCloud.Contract.Tests.Agent.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Windows;

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsLogFolderContractTests : LogFolderContractTests
{
    protected override Task<ILogFolderHarness> CreateHarnessAsync() => Task.FromResult<ILogFolderHarness>(new Harness_());

    private sealed class Harness_ : ILogFolderHarness
    {
        private readonly WindowsSandbox _sandbox = new();

        private string Folder => Path.Combine(_sandbox.Work, "state", "logs");

        private string VictimPath => Path.Combine(_sandbox.Work, "victim");

        public ILogFolder Open() => new WindowsLogFolder(new LocalPath(Folder));

        public string? Read(string name) => File.Exists(Path.Combine(Folder, name)) ? File.ReadAllText(Path.Combine(Folder, name)) : null;

        public void DeleteFolder() => Directory.Delete(Folder, recursive: true);

        public void PlantLink(string name)
        {
            File.WriteAllText(VictimPath, "untouched");
            File.CreateSymbolicLink(Path.Combine(Folder, name), VictimPath);
        }

        public string Victim() => File.ReadAllText(VictimPath);

        // The user, SYSTEM and the administrators, and nobody else.
        public bool IsPrivate(string name)
        {
            using var identity = WindowsIdentity.GetCurrent();
            string[] allowed =
            [
                identity.User!.Value,
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value,
            ];
            return new FileSystemSecurity[] { new DirectoryInfo(Folder).GetAccessControl(), new FileInfo(Path.Combine(Folder, name)).GetAccessControl() }
                .All(security => security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                    .All(rule => allowed.Contains(rule.IdentityReference.Value)));
        }

        public ValueTask DisposeAsync()
        {
            _sandbox.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

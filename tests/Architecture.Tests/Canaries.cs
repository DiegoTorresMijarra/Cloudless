// Canary types: they live in the test assembly under the DeviceCloud.Canaries.* namespace and break each
// dependency rule ON PURPOSE. CanaryTests proves that every rule fails here and only here.
// Types named Allowed* use only legal dependencies and must never be reported.
#pragma warning disable CA1050, IDE0130

namespace DeviceCloud.Canaries.Storage.Domain { public class Entity; public class DomainUsesApplication { public Application.AppService? Dep { get; init; } } public class DomainUsesAspNet { public Microsoft.AspNetCore.Http.HttpContext? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Storage.Application { public class AppService; public class ApplicationUsesInfrastructure { public Infrastructure.EfRepo? Dep { get; init; } } public class ApplicationUsesAspNet { public Microsoft.AspNetCore.Http.HttpContext? Dep { get; init; } } public class UsesAdapter { public Adapters.BlobStore.S3.S3Store? Dep { get; init; } } public class AllowedService { public Domain.Entity? Own { get; init; } public Contracts.StorageContract? Contract { get; init; } } }
namespace DeviceCloud.Canaries.Storage.Infrastructure { public class EfRepo; public class AllowedRepo { public Application.AppService? App { get; init; } public Domain.Entity? Entity { get; init; } } }
namespace DeviceCloud.Canaries.Storage.Contracts { public class StorageContract; public class ContractsUseDomain { public Domain.Entity? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Ingest.Contracts { public class IngestContract; }
namespace DeviceCloud.Canaries.Identity.Contracts { public class IdentityContract; public interface IIdentityEvent; }
namespace DeviceCloud.Canaries.Identity.Application { public class IdentityService; }
// Issue 0048: a handler of Storage for an Identity event may only reference Contracts of Identity.
namespace DeviceCloud.Canaries.Storage.Handlers { public class StorageHandlerUsesIdentityApplication { public Identity.Application.IdentityService? Dep { get; init; } } public class AllowedStorageHandler { public Identity.Contracts.IIdentityEvent? Event { get; init; } public Storage.Application.AppService? Own { get; init; } } }
namespace DeviceCloud.Canaries.Ingest.Application { public class IngestUsesStorageDomain { public Storage.Domain.Entity? Dep { get; init; } } public class AllowedUsesStorageContracts { public Storage.Contracts.StorageContract? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Backup.Contracts { public class BackupContract; }
namespace DeviceCloud.Canaries.Replication.Contracts { public class ReplicationContract; }
namespace DeviceCloud.Canaries.Ingest.Infrastructure { public class IngestUsesBackupContracts { public Backup.Contracts.BackupContract? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Backup.Application { public class BackupApplicationUsesStorageInfrastructure { public Storage.Infrastructure.EfRepo? Dep { get; init; } } public class BackupApplicationUsesReplicationContracts { public Replication.Contracts.ReplicationContract? Dep { get; init; } } public class AllowedBackupApplication { public Storage.Contracts.StorageContract? Storage { get; init; } public Ingest.Contracts.IngestContract? Ingest { get; init; } public Identity.Contracts.IdentityContract? Identity { get; init; } } }
namespace DeviceCloud.Canaries.Backup.Infrastructure { public class BackupUsesStorageApplication { public Storage.Application.AppService? Dep { get; init; } } }
// Issue 0264 (mcp.md 2.2).
namespace DeviceCloud.Canaries.Storage.Application.Ports { public interface IBlobStore; public interface INodeRepository; }
namespace DeviceCloud.Canaries.Mcp
{
    public class McpUsesDbContext { public Microsoft.EntityFrameworkCore.DbContext? Dep { get; init; } }
    public class McpUsesBlobStore { public Storage.Application.Ports.IBlobStore? Dep { get; init; } }
    public class McpUsesRepository { public Storage.Application.Ports.INodeRepository? Dep { get; init; } }
    public class AllowedTool { public Storage.Application.AppService? Dep { get; init; } public Storage.Contracts.StorageContract? Contract { get; init; } }
}
namespace DeviceCloud.Canaries.Api { public class ApiUsesDomain { public Storage.Domain.Entity? Dep { get; init; } } public class AllowedEndpoint { public Storage.Application.AppService? Dep { get; init; } public Storage.Contracts.StorageContract? Contract { get; init; } } }
namespace DeviceCloud.Canaries.Upload { public class UploadUsesAdapter { public Adapters.BlobStore.S3.S3Store? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Adapters.BlobStore.S3 { public class S3Store; public class S3UsesInfrastructure { public Storage.Infrastructure.EfRepo? Dep { get; init; } } public class AllowedS3 { public Storage.Application.AppService? App { get; init; } public Storage.Domain.Entity? Entity { get; init; } public Ingest.Contracts.IngestContract? Contract { get; init; } } }
namespace DeviceCloud.Canaries.Adapters.BlobStore.FileSystem { public class FsUsesOtherModule { public Backup.Infrastructure.BackupUsesStorageApplication? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Contracts { public class SharedUsesDomain { public Storage.Domain.Entity? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Agent.Pc { public class AgentUsesApplication { public Storage.Application.AppService? Dep { get; init; } } }
// Issue 0186 (agente-pc.md 2.2): the PC agent. The stub below stands for a package the test project does not reference.
namespace Microsoft.Data.Sqlite.Canary { public class FakeConnection; }
namespace DeviceCloud.Canaries.Agent.Pc.State.Sqlite { public class SqliteState; }
namespace DeviceCloud.Canaries.Agent.Pc.Platform.Windows { public class WindowsAdapter; public class WindowsUsesLinux { public Linux.LinuxAdapter? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Agent.Pc.Platform.Linux { public class LinuxAdapter; public class LinuxUsesWindows { public Windows.WindowsAdapter? Dep { get; init; } } }
namespace DeviceCloud.Canaries.Agent.Pc.Core
{
    public class CoreUsesWindowsAdapter { public Platform.Windows.WindowsAdapter? Dep { get; init; } }
    public class CoreUsesLinuxAdapter { public Platform.Linux.LinuxAdapter? Dep { get; init; } }
    public class CoreUsesSqliteState { public State.Sqlite.SqliteState? Dep { get; init; } }
    public class CoreUsesSqliteLibrary { public global::Microsoft.Data.Sqlite.Canary.FakeConnection? Dep { get; init; } }
#pragma warning disable CA1416
    // The real type (it reaches this project through Platform.Windows) is static, so the canary calls it.
    public class CoreUsesDpapi { public byte[] Protect() => global::System.Security.Cryptography.ProtectedData.Protect([], null, global::System.Security.Cryptography.DataProtectionScope.CurrentUser); }
    public class CoreUsesRegistry { public object? Read() => global::Microsoft.Win32.Registry.CurrentUser.GetValue("x"); }
    public class CoreUsesWinRt { public global::Windows.Networking.Connectivity.NetworkCostType Cost { get; init; } }
#pragma warning restore CA1416
    public class CoreUsesFile { public bool Exists(string path) => global::System.IO.File.Exists(path); }
    public class CoreUsesDirectoryInAsyncLambda
    {
        public Func<Task<int>> Count(string path) => async () => { await Task.Yield(); return global::System.IO.Directory.GetFiles(path).Length; };
    }
    public class CoreUsesGlobbing { public global::Microsoft.Extensions.FileSystemGlobbing.Matcher? Dep { get; init; } }
    public class AllowedCoreService
    {
        public string Join(string a, string b) => global::System.IO.Path.Combine(a, b);
        public Exception Missing() => new global::System.IO.FileNotFoundException();
        public global::System.IO.FileAttributes Attributes { get; init; }
        public global::System.IO.Stream? Content { get; init; }
    }
}
namespace DeviceCloud.Canaries.Agent.Pc.Core.Backup.Filters
{
    public class AllowedFilter { public bool Matches(string file) { var m = new global::Microsoft.Extensions.FileSystemGlobbing.Matcher(); m.AddInclude("**/*"); return global::Microsoft.Extensions.FileSystemGlobbing.MatcherExtensions.Match(m, file).HasMatches; } }
    public class FiltersExecuteMatcher
    {
        public bool Read(global::Microsoft.Extensions.FileSystemGlobbing.Matcher matcher, global::Microsoft.Extensions.FileSystemGlobbing.Abstractions.DirectoryInfoBase dir) => matcher.Execute(dir).HasMatches;
    }
    public class FiltersWrapDirectory
    {
        public object Wrap(string path) => new global::Microsoft.Extensions.FileSystemGlobbing.Abstractions.DirectoryInfoWrapper(new global::System.IO.DirectoryInfo(path));
    }
}

namespace DeviceCloud.Architecture.Tests
{
    /// <summary>Anchor used to load this assembly as the canary architecture.</summary>
    public static class CanaryAnchor;
}

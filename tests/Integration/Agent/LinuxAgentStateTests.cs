using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Linux;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Changes the umask of the process, so nothing else runs meanwhile.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UmaskCollection
{
    public const string Name = "umask";
}

[SupportedOSPlatform("linux")]
[Collection(UmaskCollection.Name)]
public sealed partial class LinuxCredentialStoreTests : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateFolder = Private | UnixFileMode.UserExecute;

    private static readonly StoredCredential Credential = new(
        "secret-token", Guid.Parse("22222222-2222-2222-2222-222222222222"), ["https://nas.local"], null, "machine",
        DateTimeOffset.UnixEpoch);

    private readonly string _work = Directory.CreateTempSubdirectory("dc-credential-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_work, recursive: true);

    private string Folder => Path.Combine(_work, "config", "devicecloud-agent");

    private string File_ => Path.Combine(Folder, "credential.json");

    private LinuxCredentialStore Store() => new(new LocalPath(Folder), _notes.Add);

    [LinuxTheory]
    [InlineData(0u)]
    [InlineData(18u)] // 022
    public async Task The_credential_is_private_from_its_creation_whatever_the_umask(uint umask)
    {
        var observed = new List<UnixFileMode>();
        var store = Store();
        store.TemporaryCreated = path => observed.Add(File.GetUnixFileMode(path));
        var previous = Umask(umask);
        try
        {
            await store.SaveAsync(Credential, default);
            await store.SaveAsync(Credential, default);
        }
        finally
        {
            Umask(previous);
        }

        Assert.Equal([Private, Private], observed);
        Assert.Equal(Private, File.GetUnixFileMode(File_));
        Assert.Equal(PrivateFolder, File.GetUnixFileMode(Folder));
        Assert.Equal(["credential.json"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName));
    }

    [LinuxFact]
    public async Task An_own_credential_that_others_can_read_is_fixed_and_noted()
    {
        await Store().SaveAsync(Credential, default);
        File.SetUnixFileMode(File_, Private | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var health = await Store().CheckAsync(default);

        Assert.Equal(new CredentialStoreHealth(CredentialStoreStatus.Secure), health);
        Assert.Equal(Private, File.GetUnixFileMode(File_));
        Assert.Contains("0600", Assert.Single(_notes));
        Assert.DoesNotContain("secret-token", _notes[0]);
    }

    [RootFact]
    public async Task A_credential_of_another_user_is_insecure_and_left_alone()
    {
        await Store().SaveAsync(Credential, default);
        Assert.Equal(0, Shell.Run("chown", "65534", File_).Code);

        var health = await Store().CheckAsync(default);

        Assert.Equal(
            new CredentialStoreHealth(CredentialStoreStatus.Insecure, CredentialStoreIssue.NotOwnedByUser, new LocalPath(File_)),
            health);
    }

    [LinuxFact]
    public async Task A_credential_that_is_a_link_is_insecure_and_not_read()
    {
        await Store().SaveAsync(Credential, default);
        var real = Path.Combine(_work, "elsewhere.json");
        File.Move(File_, real);
        File.CreateSymbolicLink(File_, real);

        Assert.Equal(CredentialStoreStatus.Insecure, (await Store().CheckAsync(default)).Status);
        await Assert.ThrowsAnyAsync<IOException>(() => Store().LoadAsync(default));
    }

    [LinuxTheory]
    [InlineData("secret-token")]
    [InlineData("{\"refreshToken\":\"secret-token\",\"formatVersion\":99}")]
    [InlineData("{\"refreshToken\":\"secret-token\"")]
    public async Task A_credential_that_cannot_be_decoded_is_invalid_data_without_the_token(string content)
    {
        await Store().SaveAsync(Credential, default);
        File.WriteAllText(File_, content);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => Store().LoadAsync(default));

        Assert.DoesNotContain("secret-token", error.ToString());
    }

    [LibraryImport("libc", EntryPoint = "umask")]
    private static partial uint Umask(uint mask);
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class RootFactAttribute : FactAttribute
{
    public RootFactAttribute() =>
        Skip = OperatingSystem.IsLinux() && Environment.IsPrivilegedProcess ? null : "Needs Linux and root to change owners.";
}

[SupportedOSPlatform("linux")]
public sealed class LinuxProcessEnvironmentTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("dc-environment-").FullName;
    private readonly Dictionary<string, string> _variables = [];

    public void Dispose() => Directory.Delete(_work, recursive: true);

    private LinuxProcessEnvironment Environment_() => new(new LinuxEnvironmentOptions
    {
        Home = _work,
        Variable = name => _variables.GetValueOrDefault(name),
        MachineIdPath = Path.Combine(_work, "machine-id"),
        BaseDirectory = "/usr/lib/somewhere",
    });

    private string LockPath => Path.Combine(_work, ".config", "devicecloud-agent", "agent.lock");

    [LinuxFact]
    public void Folders_follow_xdg_and_ignore_relative_values()
    {
        _variables["XDG_STATE_HOME"] = "relative";
        var defaults = Environment_().Paths;
        _variables["XDG_STATE_HOME"] = "/srv/state";
        _variables["XDG_CONFIG_HOME"] = "/srv/config";
        _variables["XDG_DATA_HOME"] = "/srv/data";
        var custom = Environment_().Paths;

        Assert.Equal(Path.Combine(_work, ".local/state/devicecloud-agent"), defaults.State.Value);
        Assert.Equal(Path.Combine(_work, ".config/devicecloud-agent"), defaults.Config.Value);
        Assert.Equal(Path.Combine(_work, ".local/share/devicecloud-agent"), defaults.Binaries.Value);
        Assert.Equal("/srv/state/devicecloud-agent", custom.State.Value);
        Assert.Equal("/srv/state/devicecloud-agent/logs", custom.Logs.Value);
        Assert.Equal("/srv/config/devicecloud-agent", custom.Config.Value);
        Assert.Equal("/srv/data/devicecloud-agent", custom.Binaries.Value);
    }

    [LinuxFact]
    public void The_machine_id_and_the_privilege_are_read_from_the_system()
    {
        File.WriteAllText(Path.Combine(_work, "machine-id"), "abc123\n");

        Assert.Equal("abc123", Environment_().MachineId);
        Assert.Equal(System.Environment.IsPrivilegedProcess, Environment_().IsPrivilegedUser);
    }

    [LinuxFact]
    public async Task The_lock_excludes_other_processes_even_with_another_state_folder()
    {
        await using var held = await Environment_().TryAcquireInstanceLockAsync(default);
        _variables["XDG_STATE_HOME"] = Path.Combine(_work, "other-state");

        Assert.NotNull(held);
        Assert.Null(await Environment_().TryAcquireInstanceLockAsync(default));
        Assert.Equal(1, Shell.Run("flock", "-n", LockPath, "true").Code);
    }

    [LinuxFact]
    public async Task The_lock_is_free_when_its_holder_dies_and_is_not_inherited_by_children()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LockPath)!);
        using var holder = Process.Start("flock", ["-n", "-o", LockPath, "sleep", "60"]);
        for (var i = 0; i < 500 && !File.Exists(LockPath); i++)
            await Task.Delay(10);
        await WaitUntilAsync(() => Shell.Run("flock", "-n", LockPath, "true").Code == 1);
        Assert.Null(await Environment_().TryAcquireInstanceLockAsync(default));
        holder.Kill(entireProcessTree: true);
        await holder.WaitForExitAsync();

        var held = await Environment_().TryAcquireInstanceLockAsync(default);
        Assert.NotNull(held);
        using var child = Process.Start("sleep", ["60"]);
        try
        {
            await held.DisposeAsync();
            await using var again = await Environment_().TryAcquireInstanceLockAsync(default);
            Assert.NotNull(again);
        }
        finally
        {
            child.Kill();
        }
    }

    [LinuxFact]
    public void Low_priority_is_nice_19_and_idle_io_on_every_thread()
    {
        Environment_().EnterLowPriority();

        Assert.Equal("19", File.ReadAllText("/proc/thread-self/stat").Split(") ")[1].Split(' ')[16]);
        Assert.Equal("idle", Shell.Run("ionice", "-p", System.Environment.ProcessId.ToString()).Output.Split(':')[0]);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }
}

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Windows;
using Microsoft.Win32;

namespace DeviceCloud.Contract.Tests.Agent.Windows;

/// <summary>Needs the second local user that the <c>windows-agent</c> job creates (<c>DC_SECOND_USER</c>).</summary>
public sealed class SecondUserFactAttribute : FactAttribute, Xunit.Sdk.ITraitAttribute
{
    public SecondUserFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = WindowsCategory.SkipReason;
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DC_SECOND_USER")))
            Skip = "Requires a second local user in DC_SECOND_USER and DC_SECOND_PASSWORD.";
    }
}

[SupportedOSPlatform("windows")]
[Trait("Category", WindowsCategory.Name)]
public sealed class WindowsPlatformTests : IDisposable
{
    private static readonly StoredCredential Sample = new(
        "refresh-token-in-clear", Guid.Parse("0198a1b2-0000-7000-8000-000000000001"), ["https://nas.local"],
        null, "machine-1", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

    private readonly WindowsSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private string Folder => Path.Combine(_sandbox.Work, "agent");

    private string CredentialFile => Path.Combine(Folder, "credential.bin");

    private WindowsCredentialStore Store(Action<string>? note = null) => new(new LocalPath(Folder), note);

    [WindowsFact]
    public async Task The_credential_is_not_on_disk_in_clear_and_no_copy_is_left()
    {
        await Store().SaveAsync(Sample, CancellationToken.None);
        await Store().SaveAsync(Sample, CancellationToken.None);

        var text = Encoding.Latin1.GetString(File.ReadAllBytes(CredentialFile));
        Assert.DoesNotContain("refresh-token-in-clear", text, StringComparison.Ordinal);
        Assert.Equal(["credential.bin"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName));
    }

    [WindowsFact]
    public async Task A_damaged_credential_cannot_be_decoded()
    {
        await Store().SaveAsync(Sample, CancellationToken.None);
        File.WriteAllBytes(CredentialFile, [1, 2, 3]);

        await Assert.ThrowsAsync<InvalidDataException>(() => Store().LoadAsync(CancellationToken.None));
    }

    [WindowsFact]
    public async Task An_exposed_folder_is_closed_and_reported_once()
    {
        await Store().SaveAsync(Sample, CancellationToken.None);
        WindowsSandbox.Run("icacls.exe", Folder, "/grant", "*S-1-5-11:(OI)(CI)M");

        var first = await Store().CheckAsync(CancellationToken.None);
        var second = await Store().CheckAsync(CancellationToken.None);

        Assert.Equal(
            new CredentialStoreHealth(CredentialStoreStatus.Insecure, CredentialStoreIssue.WritableByOthers, new LocalPath(Folder)),
            first);
        Assert.Equal(new CredentialStoreHealth(CredentialStoreStatus.Secure), second);
        Assert.NotNull(await Store().LoadAsync(CancellationToken.None));
    }

    [WindowsFact]
    public async Task An_exposed_file_in_a_private_folder_is_repaired()
    {
        await Store().SaveAsync(Sample, CancellationToken.None);
        WindowsSandbox.Run("icacls.exe", CredentialFile, "/grant", "*S-1-1-0:R");
        var notes = new List<string>();

        var health = await Store(notes.Add).CheckAsync(CancellationToken.None);

        Assert.Equal(new CredentialStoreHealth(CredentialStoreStatus.Secure), health);
        Assert.Single(notes);
    }

    [SecondUserFact]
    public async Task Another_user_of_the_machine_cannot_decrypt_the_credential()
    {
        await Store().SaveAsync(Sample, CancellationToken.None);

        // The bytes travel on the standard input: what is tried is DPAPI, not the ACL of the folder.
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName System.Security
            $scope = [Security.Cryptography.DataProtectionScope]::CurrentUser
            $entropy = [Text.Encoding]::UTF8.GetBytes('{{WindowsCredentialStore.Entropy}}')
            $own = [Security.Cryptography.ProtectedData]::Protect([byte[]](1,2,3), $entropy, $scope)
            $null = [Security.Cryptography.ProtectedData]::Unprotect($own, $entropy, $scope)
            'own-ok'
            try {
                $null = [Security.Cryptography.ProtectedData]::Unprotect(
                    [Convert]::FromBase64String('{{Convert.ToBase64String(File.ReadAllBytes(CredentialFile))}}'), $entropy, $scope)
                'foreign-decrypted'
            } catch { 'foreign-refused' }
            """;
        var start = new ProcessStartInfo("powershell.exe")
        {
            UserName = Environment.GetEnvironmentVariable("DC_SECOND_USER"),
            PasswordInClearText = Environment.GetEnvironmentVariable("DC_SECOND_PASSWORD"),
            Domain = Environment.MachineName,
            LoadUserProfile = true,
            WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // CreateProcessWithLogonW takes at most 1024 characters of command line, fewer than the script has.
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", "[Console]::In.ReadToEnd() | Invoke-Expression" })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(script);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.True(
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is ["own-ok", "foreign-refused"],
            $"The other user got: {output} {await error}");
    }

    [WindowsFact]
    public void The_folders_the_machine_id_and_the_privilege_come_from_windows()
    {
        var environment = new WindowsProcessEnvironment(new WindowsEnvironmentOptions { LocalAppData = _sandbox.Work });
        var state = Path.Combine(_sandbox.Work, "DeviceCloud", "Agent");
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography")!;
        using var identity = WindowsIdentity.GetCurrent();

        Assert.Equal(
            new AgentPaths(
                new LocalPath(state),
                new LocalPath(state),
                new LocalPath(Path.Combine(state, "logs")),
                new LocalPath(Path.Combine(_sandbox.Work, "Programs", "DeviceCloud Agent"))),
            environment.Paths);
        Assert.Equal(key.GetValue("MachineGuid"), environment.MachineId);
        Assert.Equal(
            identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),
            environment.IsPrivilegedUser);
    }

    [WindowsFact]
    public async Task The_task_is_created_hidden_without_a_run_value()
    {
        using var startup = new StartupSandbox();

        await startup.Registration.RegisterAsync(StartupSandbox.Executable("agent"), CancellationToken.None);

        Assert.Equal(WindowsStartupMechanism.ScheduledTask, startup.Registration.CurrentMechanism());
        Assert.Null(startup.RunValue());
        WindowsSandbox.Run("schtasks.exe", "/query", "/tn", startup.Options.TaskName);
    }

    [WindowsFact]
    public async Task A_denied_task_falls_back_to_the_run_key_and_says_so()
    {
        using var startup = new StartupSandbox();
        startup.Registration.DenyScheduledTask = true;
        var executable = StartupSandbox.Executable("agent");

        await startup.Registration.RegisterAsync(executable, CancellationToken.None);

        Assert.Equal(WindowsStartupMechanism.RunKey, startup.Registration.CurrentMechanism());
        Assert.Contains(executable.Value, startup.RunValue(), StringComparison.Ordinal);
        Assert.Equal(
            new StartupRegistrationState(StartupRegistrationStatus.Registered, executable),
            await startup.Registration.GetStateAsync(CancellationToken.None));
    }

    [WindowsFact]
    public async Task A_recycled_file_leaves_the_folder_and_is_recorded_in_the_recycle_bin()
    {
        var file = Path.Combine(_sandbox.Work, $"{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "content");
        using var identity = WindowsIdentity.GetCurrent();
        var bin = Path.Combine(Path.GetPathRoot(file)!, "$Recycle.Bin", identity.User!.Value);

        var result = await new WindowsTrashBin().MoveToTrashAsync(new LocalPath(file), CancellationToken.None);

        Assert.Equal(TrashResult.Moved, result);
        Assert.False(File.Exists(file));
        Assert.Contains(
            Directory.EnumerateFiles(bin, "$I*"),
            r => WindowsShell.RecycledPath(File.ReadAllBytes(r))?.EndsWith(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase) == true);
    }

    [WindowsFact]
    public async Task A_share_has_no_recycle_bin_and_keeps_the_file()
    {
        var file = Path.Combine(_sandbox.Work, "shared.txt");
        File.WriteAllText(file, "content");
        var share = $@"\\localhost\{file[0]}$\{file[3..]}";

        var result = await new WindowsTrashBin().MoveToTrashAsync(new LocalPath(share), CancellationToken.None);

        Assert.Equal(TrashResult.NotAvailable, result);
        Assert.True(File.Exists(file));
    }

    [WindowsFact]
    public async Task A_file_the_shell_deletes_for_good_stays_at_its_place()
    {
        var file = Path.Combine(_sandbox.Work, "kept.txt");
        File.WriteAllText(file, "content");
        var trash = new WindowsTrashBin { Shell = path => File.Delete(path.Value) };

        var result = await trash.MoveToTrashAsync(new LocalPath(file), CancellationToken.None);

        Assert.Equal(TrashResult.NotAvailable, result);
        Assert.Equal("content", File.ReadAllText(file));
        Assert.Equal(["kept.txt"], Directory.GetFiles(_sandbox.Work).Select(Path.GetFileName));
    }

    [WindowsFact]
    public async Task A_read_only_file_is_recycled_without_leaving_a_copy()
    {
        var file = Path.Combine(_sandbox.Work, $"{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "content");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var result = await new WindowsTrashBin().MoveToTrashAsync(new LocalPath(file), CancellationToken.None);

        Assert.Equal(TrashResult.Moved, result);
        Assert.Empty(Directory.GetFiles(_sandbox.Work));
    }

    [WindowsFact]
    public async Task Recycling_nothing_fails() =>
        await Assert.ThrowsAsync<FileNotFoundException>(() => new WindowsTrashBin()
            .MoveToTrashAsync(new LocalPath(Path.Combine(_sandbox.Work, "absent")), CancellationToken.None));
}

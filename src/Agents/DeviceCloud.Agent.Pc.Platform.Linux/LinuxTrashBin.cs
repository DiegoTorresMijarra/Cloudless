using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Where the trash reads the user and the mounts from; tests point these elsewhere.</summary>
public sealed class LinuxTrashOptions
{
    public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    public string MountInfoPath { get; init; } = "/proc/self/mountinfo";

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>FreeDesktop trash (agente-pc.md 9).</summary>
public sealed class LinuxTrashBin(LinuxTrashOptions? options = null) : ITrashBin
{
    private readonly LinuxTrashOptions _options = options ?? new();

    public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();
        return File.Exists(path.Value) || Directory.Exists(path.Value)
            ? Task.FromResult(TrashResult.NotAvailable)
            : throw new FileNotFoundException("Nothing to move to the trash.", path.Value);
    }
}

using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>No trash yet (0218): the caller keeps the file and reports it.</summary>
public sealed class LinuxTrashBin : ITrashBin
{
    public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ct.ThrowIfCancellationRequested();
        return File.Exists(path.Value) || Directory.Exists(path.Value)
            ? Task.FromResult(TrashResult.NotAvailable)
            : Task.FromException<TrashResult>(new FileNotFoundException("Nothing to move to the trash.", path.Value));
    }
}

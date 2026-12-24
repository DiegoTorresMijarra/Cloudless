using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>The Recycle Bin of the volume, where there is one.</summary>
public sealed class WindowsTrashBin : ITrashBin
{
    public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct) => throw new NotImplementedException();
}

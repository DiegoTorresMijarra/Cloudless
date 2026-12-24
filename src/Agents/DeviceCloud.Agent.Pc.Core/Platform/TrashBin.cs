namespace DeviceCloud.Agent.Pc.Core.Platform;

public interface ITrashBin
{
    /// <summary>FileNotFoundException if nothing exists at the path.</summary>
    Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct);
}

public enum TrashResult
{
    Moved,
    NotAvailable,
}

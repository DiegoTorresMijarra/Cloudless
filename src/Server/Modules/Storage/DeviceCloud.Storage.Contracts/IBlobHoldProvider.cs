namespace DeviceCloud.Storage.Contracts;

/// <summary>
/// Extension point of the Blob garbage collector (storage.md 3.3, Q45). A module that must keep Blobs alive (E10/E11) implements it and registers it:
/// the collector counts a hold as one more reference, so a held Blob is neither marked as an orphan nor deleted. E2 has no implementation.
/// </summary>
public interface IBlobHoldProvider
{
    /// <summary>True if the Blob with this SHA-256 (lowercase hexadecimal) must be kept.</summary>
    Task<bool> IsHeldAsync(string sha256, CancellationToken ct);
}

namespace DeviceCloud.Storage.Domain;

/// <summary>
/// The versioning policy a Folder or DeviceRoot sets for its subtree (storage.md section 2.5). It replaces the whole policy of the Space,
/// never part of it. Only <c>Folder</c> and <c>DeviceRoot</c> Nodes carry one; the use case checks the kind.
/// </summary>
public sealed record NodeVersioningOverride(NodeId NodeId, VersioningPolicy Policy, DateTimeOffset SetAt, PrincipalRef SetBy);

/// <summary>State of a Blob row in the index (storage.md section 2.1). Only a <see cref="Present"/> Blob can be referenced.</summary>
public enum BlobState
{
    /// <summary>Reserved before the PUT to the engine.</summary>
    Pending,

    Present,

    /// <summary>The garbage collector is deleting it: nobody can reserve or reference it.</summary>
    Deleting,
}

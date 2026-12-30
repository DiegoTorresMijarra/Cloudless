using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>What a commit is about to do, read under the lock of the parent and of the File.</summary>
internal sealed record LockedCommit(Node Parent, Node File, bool FileCreated, IReadOnlyList<FileVersion> Existing, VersionAdmission Admission, VersioningPolicy Policy);

using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application;

/// <summary>The single result of <see cref="IBlobStore.OpenReadAsync"/> for a hash that is not in the engine (question P1 of issue 0001, Q46).</summary>
public sealed class BlobNotFoundException(BlobHash hash)
    : Exception($"The Blob {hash} does not exist in the Blob store.")
{
    public BlobHash Hash { get; } = hash;
}

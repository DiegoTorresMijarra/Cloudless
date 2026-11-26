namespace DeviceCloud.Adapters.BlobStore.S3;

/// <summary>The S3 adapter is misconfigured (for example, the container does not exist). It is not a "Blob not found".</summary>
public sealed class BlobStoreConfigurationException(string message) : Exception(message);

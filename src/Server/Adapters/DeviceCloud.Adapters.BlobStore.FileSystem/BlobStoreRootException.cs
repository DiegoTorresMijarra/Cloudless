namespace DeviceCloud.Adapters.BlobStore.FileSystem;

/// <summary>The root directory of the FileSystem adapter cannot be used (it is not a directory or is not writable). The message names the path.</summary>
public sealed class BlobStoreRootException(string message, Exception? inner = null) : Exception(message, inner);

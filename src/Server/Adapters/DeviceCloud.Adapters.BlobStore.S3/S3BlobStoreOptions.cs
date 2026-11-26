namespace DeviceCloud.Adapters.BlobStore.S3;

/// <summary>Engines the S3 adapter has a profile for (ADR-0005).</summary>
public enum S3EngineProfile
{
    SeaweedFs,
    RustFs,
}

/// <summary>Configuration of <see cref="S3BlobStore"/>. Section <c>BlobStore:S3</c> of the Host (endpoint and credentials come from configuration).</summary>
public sealed class S3BlobStoreOptions
{
    public const string SectionName = "BlobStore:S3";

    /// <summary>Engine profile. Required: the choice of engine is not made here (ADR-0005, spike S1).</summary>
    public S3EngineProfile? Profile { get; set; }

    internal S3EngineProfile RequiredProfile =>
        Profile ?? throw new InvalidOperationException($"{SectionName}:Profile is required (SeaweedFs or RustFs).");

    /// <summary>Keys per page of the listing (MaxKeys); 1,000 is the S3 maximum. Internal: tests lower it to force several pages.</summary>
    internal int ListPageSize { get; set; } = 1000;

    /// <summary>Base URL of the engine, for example <c>http://blobstore:9000</c>. Path-style addressing is always used.</summary>
    public string Endpoint { get; set; } = "http://blobstore:9000";

    public string AccessKey { get; set; } = "";

    public string SecretKey { get; set; } = "";

    /// <summary>Name of the S3 container that holds the Blobs (configuration identifier).</summary>
    public string Bucket { get; set; } = "devicecloud-blobs";

    public string Region { get; set; } = "us-east-1";
}

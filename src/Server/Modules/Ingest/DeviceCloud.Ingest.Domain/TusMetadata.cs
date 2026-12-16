namespace DeviceCloud.Ingest.Domain;

/// <summary>The metadata of a tus creation, already parsed by the adapter (ingest.md 6.2). <c>Sha256</c> is lowercase hex without the <c>sha256:</c> prefix.</summary>
public sealed record TusMetadata(Guid RunId, string NodePath, string Sha256, long Size, DateTimeOffset MTime, long UploadLength);

/// <summary>Result of comparing tus metadata with the grant: <see cref="MismatchField"/> is the first field that differs, or null.</summary>
public readonly record struct MetadataCheck(string? MismatchField)
{
    public bool IsMatch => MismatchField is null;
}

public static class MetadataFields
{
    public const string RunId = "runId";
    public const string NodePath = "nodePath";
    public const string Sha256 = "sha256";
    public const string Size = "size";
    public const string MTime = "mtime";
    public const string UploadLength = "uploadLength";
}

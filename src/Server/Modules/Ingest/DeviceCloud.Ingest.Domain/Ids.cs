namespace DeviceCloud.Ingest.Domain;

/// <summary>Upload identifier: 128 random bits in base64url, 22 characters (ingest.md 2.1). Not a uuid v7: an ordered id is easier to guess.</summary>
public readonly record struct UploadId(string Value)
{
    public static UploadId New() => new("");
    public override string ToString() => Value;
}

/// <summary>Last segment of the URL of the tus resource: another 128 random bits.</summary>
public readonly record struct TusResourceId(string Value)
{
    public static TusResourceId New() => new("");
    public override string ToString() => Value;
}

/// <summary>Name of the staging file. Random, with no data of the user.</summary>
public readonly record struct StagingKey(string Value)
{
    public static StagingKey New() => new("");
    public override string ToString() => Value;
}

/// <summary>Token of the finalization lease (ingest.md 6.4).</summary>
public readonly record struct FinalizeToken(string Value)
{
    public static FinalizeToken New() => new("");
    public override string ToString() => Value;
}

public readonly record struct DeviceId(Guid Value);
public readonly record struct UserId(Guid Value);
public readonly record struct NodeId(Guid Value);

/// <summary>The RunId of Backup, opaque for Ingest.</summary>
public readonly record struct CorrelationId(Guid Value);

public readonly record struct QuotaReservationId(Guid Value);

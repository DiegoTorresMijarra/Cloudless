namespace DeviceCloud.Backup.Domain;

// Backup keeps its own identifier types: a domain never references the Domain of another module (ADR-0002).
public readonly record struct UserId(Guid Value)
{
    public static UserId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

public readonly record struct DeviceId(Guid Value)
{
    public static DeviceId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

public readonly record struct SpaceId(Guid Value)
{
    public static SpaceId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

public readonly record struct NodeId(Guid Value)
{
    public static NodeId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

public readonly record struct BackupJobId(Guid Value)
{
    public static BackupJobId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

public readonly record struct BackupRunId(Guid Value)
{
    public static BackupRunId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

public readonly record struct PendingDeletionId(Guid Value)
{
    public static PendingDeletionId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

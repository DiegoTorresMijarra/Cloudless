namespace DeviceCloud.Storage.Domain;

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

public readonly record struct FileVersionId(Guid Value)
{
    public static FileVersionId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

/// <summary>A user of the installation. Own value object: Storage does not reference <c>Identity.Domain</c> (issue 0041).</summary>
public readonly record struct UserId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

/// <summary>A Device of the installation (own value object, same reason as <see cref="UserId"/>).</summary>
public readonly record struct DeviceId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

public enum PrincipalType
{
    User,
    Device,
    Token,
}

/// <summary>Who acted: the kind and id of the principal plus the user that owns it (the user that quotas are charged to).</summary>
public readonly record struct PrincipalRef(PrincipalType Type, Guid Id, UserId OwnerUserId)
{
    public static PrincipalRef ForUser(UserId user) => new(PrincipalType.User, user.Value, user);
}

public readonly record struct QuotaReservationId(Guid Value)
{
    public static QuotaReservationId New() => new(Guid.CreateVersion7());
    public override string ToString() => Value.ToString();
}

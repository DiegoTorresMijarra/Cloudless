using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Devices;

/// <summary>A Device as listings show it. <c>Status</c> is <c>active</c>, <c>relink_required</c> or <c>revoked</c>; the credential is never included.</summary>
public sealed record DeviceSummary(Guid Id, Guid UserId, string Name, string Platform, string Status, DateTimeOffset LinkedAt, DateTimeOffset? RelinkedAt,
    DateTimeOffset? LastSeenAt, DateTimeOffset? RevokedAt);

public sealed record ListDevicesResult(IReadOnlyList<DeviceSummary>? Devices, string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

public sealed record DeviceCommandResult(string? ErrorCode)
{
    public bool Succeeded => ErrorCode is null;
}

internal static class DeviceManagementSupport
{
    public static DeviceSummary Summarize(Device d) => new(d.Id.Value, d.UserId.Value, d.Name, PlatformNames.Name(d.Platform), StatusName(d.Status),
        d.LinkedAt, d.RelinkedAt, d.LastSeenAt, d.RevokedAt);

    public static string StatusName(DeviceStatus status) => status switch
    {
        DeviceStatus.Active => "active",
        DeviceStatus.RelinkRequired => "relink_required",
        _ => "revoked",
    };

    /// <summary>
    /// The Device of a manageable owner, or the error. The owner always may. A plain user asking for a Device that is not theirs gets
    /// <c>device_not_found</c> (ids are not probed) and the attempt is audited; an admin is judged by <see cref="UserManagementPolicy"/>
    /// over the owner (provisional rule Q19), and refused with <c>user_not_manageable</c>, audited.
    /// </summary>
    public static async Task<(Device? Device, User? Actor, string? Error)> ResolveAsync(IUserRepository users, IDeviceRepository devices,
        IAuditLog audit, TimeProvider clock, IAdministrationScope scope, Guid actorUserId, Guid deviceId, string operation, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null)
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, operation, deviceId, sourceAddress, ct);
            return (null, null, IdentityErrorCodes.InsufficientRole);
        }

        var device = await devices.GetAsync(new DeviceId(deviceId), ct);
        if (device is null)
            return (null, actor, IdentityErrorCodes.DeviceNotFound);
        if (device.UserId == actor.Id)
            return (device, actor, null);

        if (actor.Role == GlobalRole.User)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, IdentityErrorCodes.DeviceNotFound, operation, deviceId, sourceAddress, ct);
            return (null, actor, IdentityErrorCodes.DeviceNotFound);
        }

        var owner = await users.GetAsync(device.UserId, ct);
        var denied = owner is null ? IdentityErrorCodes.DeviceNotFound : await EvaluateAsync(scope, actor, owner, ct);
        if (denied is not null)
        {
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, denied, operation, deviceId, sourceAddress, ct);
            return (null, actor, denied);
        }

        return (device, actor, null);
    }

    public static async Task<string?> EvaluateAsync(IAdministrationScope scope, User actor, User owner, CancellationToken ct) =>
        UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role), new UserManagementTarget(owner.Id, owner.Role, owner.Status),
            UserOperation.ManageDevices, activeSuperadminCount: 0,
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, owner.Id, ct)).DeniedCode;
}

/// <summary>
/// Use case <c>ListDevices</c>: the Devices of the actor, or of another user when the policy allows it (superadmin: anyone; admin: users;
/// a plain user: only themselves, <c>user_not_manageable</c> otherwise and audited).
/// </summary>
public sealed class ListDevices(IUserRepository users, IDeviceRepository devices, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "device.list";

    public async Task<ListDevicesResult> ExecuteAsync(Guid actorUserId, Guid? ownerId, bool includeRevoked, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null)
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, null, sourceAddress, ct);
            return new ListDevicesResult(null, IdentityErrorCodes.InsufficientRole);
        }

        var owner = ownerId ?? actor.Id.Value;
        if (owner != actor.Id.Value)
        {
            var target = await users.GetAsync(new UserId(owner), ct);
            if (target is null && actor.Role != GlobalRole.User)
                return new ListDevicesResult(null, IdentityErrorCodes.UserNotFound);

            var denied = target is null ? IdentityErrorCodes.UserNotManageable : await DeviceManagementSupport.EvaluateAsync(scope, actor, target, ct);
            if (denied is not null)
            {
                await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, denied, Operation, owner, sourceAddress, ct);
                return new ListDevicesResult(null, denied);
            }
        }

        var found = await devices.ListByUserAsync(new UserId(owner), includeRevoked, ct);
        return new ListDevicesResult([.. found.Select(DeviceManagementSupport.Summarize)], null);
    }
}

/// <summary>Use case <c>RenameDevice</c>: the owner, or whoever may manage the owner. An invalid name is <c>invalid_device_name</c>.</summary>
public sealed class RenameDevice(IUserRepository users, IDeviceRepository devices, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "device.rename";

    public async Task<DeviceCommandResult> ExecuteAsync(Guid actorUserId, Guid deviceId, string? name, string? sourceAddress, CancellationToken ct)
    {
        var (device, _, error) = await DeviceManagementSupport.ResolveAsync(users, devices, audit, clock, scope, actorUserId, deviceId, Operation, sourceAddress, ct);
        if (device is null)
            return new DeviceCommandResult(error);

        try
        {
            device.Rename(name ?? "");
            await devices.UpdateAsync(device, ct);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.InvalidDeviceName)
        {
            return new DeviceCommandResult(e.Code);
        }
        catch (IdentityConcurrencyException)
        {
            return new DeviceCommandResult(IdentityErrorCodes.ConcurrentUpdate); // another request changed the Device first (409)
        }
        return new DeviceCommandResult(null);
    }
}

/// <summary>
/// Use case <c>RevokeDevice</c> (identity.md 6.5): sets <c>RevokedAt</c>, revokes the Sessions of the Device, invalidates the relink
/// code that targets it, publishes <see cref="DeviceRevoked"/> and audits <c>identity.device.revoked</c>. Revoking twice is
/// <c>device_already_revoked</c>.
/// </summary>
public sealed class RevokeDevice(IUserRepository users, IDeviceRepository devices, IDeviceLinkCodeRepository codes, IIdentityProvider provider,
    IIdentityEventPublisher events, IAuditLog audit, TimeProvider clock, IAdministrationScope scope)
{
    private const string Operation = "device.revoke";

    public async Task<DeviceCommandResult> ExecuteAsync(Guid actorUserId, Guid deviceId, string? sourceAddress, CancellationToken ct)
    {
        var (device, actor, error) = await DeviceManagementSupport.ResolveAsync(users, devices, audit, clock, scope, actorUserId, deviceId, Operation, sourceAddress, ct);
        if (device is null || actor is null)
            return new DeviceCommandResult(error);

        var now = clock.GetUtcNow();
        try
        {
            device.Revoke(actor.Id, now);
            await devices.UpdateAsync(device, ct);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.DeviceAlreadyRevoked)
        {
            return new DeviceCommandResult(e.Code);
        }
        catch (IdentityConcurrencyException)
        {
            return new DeviceCommandResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        await provider.RevokeSessionsAsync(new SessionQuery { DeviceId = device.Id, Status = SessionStatus.Active }, ct);
        await codes.InvalidateActiveForDeviceAsync(device.Id, now, ct);
        await events.PublishAsync(new DeviceRevoked(device.Id.Value, device.UserId.Value), ct);
        await audit.RecordAsync(new AuditRecord(now, AuditPrincipal.User(actor.Id.Value), IdentityAuditActions.DeviceRevoked, AuditOutcome.Succeeded,
            null, device.Id.Value, new Dictionary<string, string> { ["name"] = device.Name, ["ownerId"] = device.UserId.Value.ToString() }, sourceAddress), ct);
        return new DeviceCommandResult(null);
    }
}

/// <summary>
/// Use case <c>ForceDeviceRelink</c> (identity.md 6.6, point 7; Q69; issue 0135): the owner moves an Active Device to RelinkRequired
/// because its agent lost the response of the redemption. Only the owner: anyone else, admins included, gets <c>device_not_found</c>
/// (audited). The credential read is cleared with a conditional update on that same Session; only if it changed a row is that Session
/// (and no other) revoked and <c>identity.device.relink_forced</c> audited. No event is published.
/// </summary>
public sealed class ForceDeviceRelink(IUserRepository users, IDeviceRepository devices, IIdentityProvider provider, IAuditLog audit, TimeProvider clock)
{
    private const string Operation = "device.force_relink";

    public async Task<DeviceCommandResult> ExecuteAsync(Guid actorUserId, Guid deviceId, string? sourceAddress, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, actorUserId, ct);
        if (actor is null)
        {
            await AccessDenied.RecordAsync(audit, clock, actorUserId, IdentityErrorCodes.InsufficientRole, Operation, deviceId, sourceAddress, ct);
            return new DeviceCommandResult(IdentityErrorCodes.InsufficientRole);
        }

        var device = await devices.GetAsync(new DeviceId(deviceId), ct);
        if (device is null)
            return new DeviceCommandResult(IdentityErrorCodes.DeviceNotFound);

        SessionId read;
        try
        {
            read = device.EnsureRelinkCanBeForcedBy(actor.Id);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.DeviceNotFound)
        {
            // Not the owner (admins and superadmins included): the id is not confirmed, and the attempt is audited.
            await AccessDenied.RecordAsync(audit, clock, actor.Id.Value, e.Code, Operation, deviceId, sourceAddress, ct);
            return new DeviceCommandResult(e.Code);
        }
        catch (IdentityDomainException e) when (e.Code == IdentityErrorCodes.DeviceNotActive)
        {
            return new DeviceCommandResult(e.Code);
        }

        // Conditional on the Session read: a reuse_detected or a relink that got there first wins, and nothing else is touched.
        if (!await devices.TryClearCredentialAsync(device.Id, read, ct))
            return new DeviceCommandResult(IdentityErrorCodes.DeviceNotActive);

        var now = clock.GetUtcNow();
        var principal = AuditPrincipal.User(actor.Id.Value);
        try
        {
            await provider.RevokeSessionAsync(read, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The Device no longer accepts that Session (its CredentialId is null, Q64); the failure is audited, not fatal.
            await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.SessionRevocationFailed, AuditOutcome.Failed, null,
                device.Id.Value, new Dictionary<string, string> { ["reason"] = "relink_forced" }, sourceAddress), ct);
        }

        await audit.RecordAsync(new AuditRecord(now, principal, IdentityAuditActions.DeviceRelinkForced, AuditOutcome.Succeeded, null, device.Id.Value,
            new Dictionary<string, string> { ["name"] = device.Name, ["ownerId"] = device.UserId.Value.ToString() }, sourceAddress), ct);
        return new DeviceCommandResult(null);
    }
}

/// <summary>
/// Use case <c>ReleaseOwnDeviceCredential</c> (identity.md 13.1, issue 0182): the agent unlinks its own Device and keeps it, in
/// RelinkRequired. The credential read is cleared with a conditional update on the Session of the request; only if it changed a row is
/// that Session (and no other) revoked and <c>identity.device.unlinked</c> audited. No event is published.
/// </summary>
public sealed class ReleaseOwnDeviceCredential(IDeviceRepository devices, IIdentityProvider provider, IAuditLog audit, TimeProvider clock)
{
    public async Task<DeviceCommandResult> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        // The Device is always the one of the Session, never one named by the caller.
        var device = await devices.GetAsync(new DeviceId(principal.PrincipalId), ct);
        var session = new SessionId(principal.SessionId!.Value);
        if (device is null || !await devices.TryClearCredentialAsync(device.Id, session, ct))
            return new DeviceCommandResult(IdentityErrorCodes.DeviceNotActive);

        var now = clock.GetUtcNow();
        var auditPrincipal = AuditPrincipal.Device(device.Id.Value, device.UserId.Value);
        try
        {
            await provider.RevokeSessionAsync(session, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The Device no longer accepts that Session (its CredentialId is null, Q64); the failure is audited, not fatal.
            await audit.RecordAsync(new AuditRecord(now, auditPrincipal, IdentityAuditActions.SessionRevocationFailed, AuditOutcome.Failed, null,
                device.Id.Value, new Dictionary<string, string> { ["reason"] = "unlinked" }, sourceAddress), ct);
        }

        await audit.RecordAsync(DeviceUnlinkAudit.Record(now, device, revoke: false, sourceAddress), ct);
        return new DeviceCommandResult(null);
    }
}

/// <summary>Use case <c>RevokeDevice</c> with the Device itself as principal (identity.md 13.1, issue 0182).</summary>
public sealed class RevokeOwnDevice(IDeviceRepository devices, IDeviceLinkCodeRepository codes, IIdentityProvider provider,
    IIdentityEventPublisher events, IAuditLog audit, TimeProvider clock)
{
    public async Task<DeviceCommandResult> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        var device = await devices.GetAsync(new DeviceId(principal.PrincipalId), ct);
        if (device is null || device.RevokedAt is not null || device.CredentialId?.Value != principal.SessionId)
            return new DeviceCommandResult(IdentityErrorCodes.DeviceNotActive);

        var now = clock.GetUtcNow();
        try
        {
            device.RevokeBySelf(now);
            await devices.UpdateAsync(device, ct);
        }
        catch (IdentityConcurrencyException)
        {
            return new DeviceCommandResult(IdentityErrorCodes.ConcurrentUpdate);
        }

        await provider.RevokeSessionsAsync(new SessionQuery { DeviceId = device.Id, Status = SessionStatus.Active }, ct);
        await codes.InvalidateActiveForDeviceAsync(device.Id, now, ct);
        await events.PublishAsync(new DeviceRevoked(device.Id.Value, device.UserId.Value), ct);
        await audit.RecordAsync(DeviceUnlinkAudit.Record(now, device, revoke: true, sourceAddress), ct);
        return new DeviceCommandResult(null);
    }
}

/// <summary>Audit record of <c>identity.device.unlinked</c> (issue 0182); the principal is the Device.</summary>
internal static class DeviceUnlinkAudit
{
    public static AuditRecord Record(DateTimeOffset now, Device device, bool revoke, string? sourceAddress) =>
        new(now, AuditPrincipal.Device(device.Id.Value, device.UserId.Value), IdentityAuditActions.DeviceUnlinked, AuditOutcome.Succeeded,
            null, device.Id.Value, new Dictionary<string, string>
            {
                ["revoke"] = revoke ? "true" : "false",
                ["name"] = device.Name,
                ["ownerId"] = device.UserId.Value.ToString(),
            }, sourceAddress);
}

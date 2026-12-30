using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Identity.Application.Approvals;

/// <summary>
/// Approvable operation <c>identity.manage_user</c> (identity.md 15.11, issue 0289): the AI asks, the owner approves and the PWA
/// use cases run with the approver. The AI must not learn whether a user exists: the request never depends on it, the fingerprint
/// is an opaque hash and every execution failure is hidden from the requester.
/// </summary>
public sealed class ManageUserApproval(IUserRepository users, CreateUser create, DeactivateUser deactivate, ReactivateUser reactivate,
    UnlockUser unlock, UpdateUserProfile updateProfile, IAdministrationScope scope) : IApprovalOperation
{
    private const string Create = "create";
    private const string Deactivate = "deactivate";
    private const string Reactivate = "reactivate";
    private const string Unlock = "unlock";
    private const string UpdateProfile = "update_profile";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private sealed record Parameters(string? Operation, string? UserName, string? DisplayName);

    private sealed record Request(string Operation, UserName UserName, string? DisplayName);

    public string Operation => "identity.manage_user";

    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public bool RequiresReauthentication => true;

    public bool HidesTargetChange => true;

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (requester.Role is not (ContractsRole.Admin or ContractsRole.Superadmin))
            return new ApprovalPreparation.Rejected(IdentityErrorCodes.UserManagementNotAllowed);
        var (request, error) = Parse(parameters);
        if (request is null) return new ApprovalPreparation.Rejected(error!);

        var name = $"«{request.UserName.Value}»";
        var summary = request.Operation switch
        {
            Create => $"Crear el usuario {name} con rol user",
            Deactivate => $"Desactivar el usuario {name}",
            Reactivate => $"Reactivar el usuario {name}",
            Unlock => $"Desbloquear el usuario {name}",
            _ => $"Cambiar el perfil del usuario {name}",
        };
        return new ApprovalPreparation.Ok([], await FingerprintAsync(parameters, ct), summary,
            request.DisplayName is null ? null : JsonSerializer.SerializeToElement(
                new[] { new { label = "Nombre visible", value = DisplayText.Clean(request.DisplayName) } }));
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        var request = Parse(parameters).Request ?? throw new InvalidOperationException("The stored parameters are not valid.");
        var user = await FindAsync(request.UserName, ct);
        // The display name is shown only to who may see that user in the PWA.
        var visible = user is not null && await CanViewAsync(approver, user, ct);
        var details = new List<object>
        {
            new
            {
                label = "Operación",
                value = request.Operation switch
                {
                    Create => "crear con rol user",
                    Deactivate => "desactivar",
                    Reactivate => "reactivar",
                    Unlock => "desbloquear",
                    _ => "cambiar el nombre visible",
                },
            },
        };
        if (request.DisplayName is { } displayName)
            details.Add(new { label = "Nombre visible nuevo", value = DisplayText.Clean(displayName) });
        string[] warnings = request.Operation == Deactivate
            ? ["Se cerrarán todas sus Sesiones y se revocarán sus Dispositivos y Tokens."]
            : [];
        var content = JsonSerializer.SerializeToElement(new
        {
            targets = Array.Empty<object>(),
            principal = new
            {
                type = "user",
                name = request.UserName.Value,
                displayName = visible ? DisplayText.Clean(user!.DisplayName) : null,
                exists = user is not null,
            },
            details,
            warnings,
        });
        return new ApprovalView(content, Hash(JsonSerializer.SerializeToUtf8Bytes(content)));
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        var request = Parse(parameters).Request ?? throw new InvalidOperationException("The stored parameters are not valid.");
        var user = await FindAsync(request.UserName, ct);
        var state = user is null
            ? "absent"
            : JsonSerializer.Serialize(new { user.Id.Value, user.Status, user.Role, user.DisplayName });
        return JsonSerializer.SerializeToElement(new[]
        {
            new { userName = request.UserName.Normalized.Value, state = Hash(Encoding.UTF8.GetBytes(state)) },
        });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        var (request, error) = Parse(parameters);
        if (request is null) return Hidden(error!);

        if (request.Operation == Create)
        {
            var created = await create.ExecuteAsync(new CreateUserCommand(approver.UserId, request.UserName.Value, request.DisplayName,
                "user", SourceAddress: null), ct);
            return created.ErrorCode is { } code
                ? Hidden(code)
                : new ApprovalExecution.Succeeded(Public(request, created.User!.Id),
                    JsonSerializer.SerializeToElement(new { url = created.Invitation!.Url, expiresAt = created.Invitation.ExpiresAt }));
        }

        if (await FindAsync(request.UserName, ct) is not { } user) return Hidden(IdentityErrorCodes.UserNotFound);
        var id = user.Id.Value;
        var result = request.Operation switch
        {
            Deactivate => await deactivate.ExecuteAsync(approver.UserId, id, null, ct),
            Reactivate => await reactivate.ExecuteAsync(approver.UserId, id, null, ct),
            Unlock => await unlock.ExecuteAsync(approver.UserId, id, null, ct),
            _ => await updateProfile.ExecuteAsync(approver.UserId, id, request.DisplayName, null, ct),
        };
        return result.ErrorCode is { } failure ? Hidden(failure) : new ApprovalExecution.Succeeded(Public(request, id));
    }

    private static ApprovalExecution.Failed Hidden(string code) => new(code) { HiddenFromRequester = true };

    private static JsonElement Public(Request request, Guid userId) =>
        JsonSerializer.SerializeToElement(new { operation = request.Operation, userName = request.UserName.Value, userId });

    private Task<User?> FindAsync(UserName name, CancellationToken ct) => users.FindByUserNameAsync(name.Normalized, ct);

    private async Task<bool> CanViewAsync(CurrentPrincipal approver, User target, CancellationToken ct)
    {
        var actor = await UserManagementSupport.ActiveActorAsync(users, approver.UserId, ct);
        return actor is not null && UserManagementPolicy.Evaluate(new UserManagementActor(actor.Id, actor.Role),
            new UserManagementTarget(target.Id, target.Role, target.Status), UserOperation.View, activeSuperadminCount: 0,
            targetAssigned: await UserManagementSupport.IsAssignedAsync(scope, actor, target.Id, ct)).IsAllowed;
    }

    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));

    private static (Request? Request, string? Error) Parse(JsonElement parameters)
    {
        Parameters? p;
        try
        {
            p = parameters.Deserialize<Parameters>(Strict);
        }
        catch (JsonException)
        {
            return (null, IdentityErrorCodes.InvalidRequest);
        }
        if (p?.Operation is not (Create or Deactivate or Reactivate or Unlock or UpdateProfile))
            return (null, IdentityErrorCodes.InvalidRequest);
        var named = p.Operation is Create or UpdateProfile;
        if (!named && p.DisplayName is not null) return (null, IdentityErrorCodes.InvalidRequest);
        if (!UserName.TryCreate(p.UserName, out var userName)) return (null, IdentityErrorCodes.InvalidUserName);
        if (!named) return (new Request(p.Operation, userName, null), null);
        try
        {
            // The rule of the display name lives in the aggregate.
            var probe = User.Create(UserId.New(), userName, p.DisplayName ?? "", GlobalRole.User, null, default);
            return (new Request(p.Operation, userName, probe.DisplayName), null);
        }
        catch (IdentityDomainException e)
        {
            return (null, e.Code);
        }
    }
}

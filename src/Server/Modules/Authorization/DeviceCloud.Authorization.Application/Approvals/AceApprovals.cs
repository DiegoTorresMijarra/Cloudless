using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Authorization.Application.Approvals;

/// <summary>
/// The approvable operations over the ACEs of a Node (authorization.md §16.2, mcp.md §4.5, issue 0287). The principal is
/// asked for by name, which stays a text of the AI until the approver looks at it: nothing that answers the request
/// (preparation, summary, fingerprint, public result) resolves it, so the AI cannot find out whether it exists.
/// </summary>
public abstract class AceApproval(IStorageQueries storage, IIdentityQueries identity, IAuthorizationService authorization,
    INodeAclRepository acls, IGroupRepository groups, AclService useCases) : IApprovalOperation
{
    private const string InvalidRequest = "invalid_request";
    private const string TargetChanged = "approval_target_changed";
    private const string UserType = "user";
    private const string GroupType = "group";
    private const int MaxName = 256;
    private const int Page = 500;

    private static readonly (string Action, string Label)[] Labels =
    [
        ("read", "Ver y descargar"), ("history", "Ver Versiones anteriores"), ("write", "Crear y modificar"),
        ("move", "Mover y renombrar"), ("delete", "Enviar a la papelera"), ("restore", "Restaurar"), ("share", "Compartir"),
        ("admin", "Administrar"), ("backup.manage", "Gestionar copias de seguridad"), ("token.issue", "Crear Tokens"),
    ];

    /// <summary>The version of the ACL read by the last check of the fingerprint, which the execution demands.</summary>
    private long? _version;

    private sealed record Parameters(Guid NodeId, string Type, string Name, IReadOnlyList<string> Allow, IReadOnlyList<string> Deny);

    private sealed record Principal(Guid Id, string Name, string DisplayName, int? Members);

    public abstract string Operation { get; }

    /// <summary>Whether the operation removes the ACE, in which case it takes no actions.</summary>
    protected abstract bool Removes { get; }

    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    public bool RequiresReauthentication => true;

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        var (request, error) = Parse(parameters);
        if (request is null)
            return new ApprovalPreparation.Rejected(error!);
        var node = await ReadableNodeAsync(requester, request.NodeId, ct);
        if (node is null)
            return new ApprovalPreparation.Rejected(AclErrors.NodeNotFound);

        if ((await storage.GetNodeLocationAsync(request.NodeId, ct))?.Kind == StorageNodeKind.File)
            return new ApprovalPreparation.Rejected(AclErrors.NotAFolder);

        // The name is what the AI asked for: it is shown apart, never in the summary (N5).
        var who = request.Type == GroupType ? "un grupo" : "un usuario";
        return new ApprovalPreparation.Ok([request.NodeId], Fingerprint(request.NodeId, await VersionAsync(request.NodeId, ct)),
            Summary(request, who, DisplayText.Quote(node)), AiText.Of((request.Type == GroupType ? "Grupo" : "Usuario", request.Name)));
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        var (request, _) = Parse(parameters);
        var node = request is null ? null : await ReadableNodeAsync(approver, request.NodeId, ct);
        if (request is null || node is null)
            return View(new { targets = Array.Empty<object>(), details = Array.Empty<object>(), warnings = new[] { "La carpeta ya no está disponible." } }, null);

        var principal = await ResolveAsync(request, ct);
        var details = new List<object>();
        var warnings = new List<string>();
        var allow = ParsedMask(request.Allow);

        var deny = ParsedMask(request.Deny);

        if (await MaySeeAclAsync(approver, request.NodeId, ct))
        {
            var current = principal is null
                ? null
                : (await acls.GetAsync(request.NodeId, ct))?.Aces.FirstOrDefault(a => a.Principal == Reference(request.Type, principal.Id));
            details.Add(new { label = "Permisos actuales", value = Describe(current?.Allow ?? default, current?.Deny ?? default) });
            Warn(warnings, allow);
            if (current is not null && ((current.Allow & ~allow) != 0 || (deny & ~current.Deny) != 0))
                warnings.Add("Se le quita acceso.");
            if (current is not null && (current.Deny & ~deny) != 0)
                warnings.Add("Se quita una denegación: puede ganar acceso por una carpeta superior o por un grupo.");
        }
        else
        {
            Warn(warnings, allow);
            warnings.Add("No puedes ver los permisos actuales de esta carpeta.");
        }

        if (Removes)
            warnings.Add("Pasarán a valer los permisos heredados.");
        if (principal?.Members is { } members)
            details.Add(new { label = "Miembros del grupo", value = members.ToString(CultureInfo.InvariantCulture) });

        var content = new
        {
            targets = new[] { new { role = "target", kind = "folder", name = DisplayText.Clean(node), path = await PathOfAsync(approver, request.NodeId, ct) } },
            principal = new
            {
                type = request.Type,
                name = DisplayText.Clean(principal?.Name ?? request.Name, MaxName),
                displayName = principal?.DisplayName is { } shown ? DisplayText.Clean(shown) : null,
                exists = principal is not null,
            },
            permissions = new { allow = Actions(allow), deny = Actions(deny) },
            details,
            warnings,
        };
        return View(content, principal?.Id);
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        var (request, _) = Parse(parameters);
        if (request is null)
            return JsonSerializer.SerializeToElement(new { });
        _version = await VersionAsync(request.NodeId, ct);
        return Fingerprint(request.NodeId, _version.Value);
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        var (request, error) = Parse(parameters);
        if (request is null)
            return new ApprovalExecution.Failed(error!);

        // A name that does not exist goes through the use case all the same, with an id of nobody: the checks on the Node
        // and on the approver answer in the same order whether it exists or not.
        var id = (await ResolveAsync(request, ct))?.Id ?? Guid.NewGuid();
        var result = Removes
            ? await useCases.RemoveAceAsync(approver, request.NodeId, request.Type, id, _version, ct)
            : await useCases.SetAceAsync(approver, request.NodeId, request.Type, id, request.Allow, request.Deny, _version, ct);
        if (!result.Succeeded)
        {
            var code = result.Error == AclErrors.AclVersionMismatch ? TargetChanged : result.Error!;
            return new ApprovalExecution.Failed(code) { HiddenFromRequester = TellsAboutThePrincipal(code) };
        }
        return new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(new { nodeId = request.NodeId }));
    }

    /// <summary>The codes that depend on who the principal is: the AI only learns that the execution failed.</summary>
    private static bool TellsAboutThePrincipal(string code) => code is AclErrors.PrincipalNotFound or AclErrors.PrincipalNotActive
        or AclErrors.AceAffectsSelf or AclErrors.ShareExceedsOwnPermissions or AclErrors.AceNotFound or AclErrors.AclTooLarge;

    /// <summary>The whole path of the folder, eliding the parts the approver cannot read.</summary>
    private async Task<string> PathOfAsync(CurrentPrincipal approver, Guid nodeId, CancellationToken ct)
    {
        var chain = (await storage.GetAncestorIdsAsync(nodeId, ct)).Reverse().ToList();
        if (chain.Count == 0)
            chain.Add(nodeId);
        var names = await storage.GetNodeNamesAsync(chain, ct);
        var parts = new List<string>();
        foreach (var id in chain)
        {
            var readable = await authorization.AuthorizeAsync(approver, DeviceCloud.Authorization.Contracts.NodeActions.Read, id, ct) is AuthorizationDecision.Allowed;
            var part = readable && names.TryGetValue(id, out var name) ? DisplayText.Clean(name) : "…";
            if (part != "…" || parts.Count == 0 || parts[^1] != "…")
                parts.Add(part);
        }

        return string.Join('/', parts);
    }

    private (Parameters? Request, string? Error) Parse(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object)
            return (null, InvalidRequest);

        Guid? nodeId = null;
        string? type = null, name = null;
        List<string>? allow = null, deny = null;
        foreach (var property in parameters.EnumerateObject())
        {
            var value = property.Value;
            switch (property.Name)
            {
                case "nodeId" when value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id):
                    nodeId = id;
                    break;
                case "principal" when value.ValueKind == JsonValueKind.Object:
                    foreach (var part in value.EnumerateObject())
                    {
                        if (part.Value.ValueKind != JsonValueKind.String)
                            return (null, InvalidRequest);
                        if (part.Name == "type")
                            type = part.Value.GetString();
                        else if (part.Name == "name")
                            name = part.Value.GetString();
                        else
                            return (null, InvalidRequest);
                    }

                    break;
                case "allow" when !Removes && Strings(value) is { } list:
                    allow = list;
                    break;
                case "deny" when !Removes && Strings(value) is { } list:
                    deny = list;
                    break;
                case "remove" when value.ValueKind == (Removes ? JsonValueKind.True : JsonValueKind.False):
                    break;
                default:
                    return (null, InvalidRequest);
            }
        }

        if (nodeId is null || type is null || string.IsNullOrWhiteSpace(name) || name.Length > MaxName)
            return (null, InvalidRequest);
        if (type is not (UserType or GroupType))
            return (null, AclErrors.InvalidPrincipalType);

        var request = new Parameters(nodeId.Value, type, name, allow ?? [], deny ?? []);
        return Removes ? (request, null) : Validate(request);
    }

    /// <summary>The rules of an ACE that need no principal, with the codes of the use case.</summary>
    private static (Parameters? Request, string? Error) Validate(Parameters request)
    {
        try
        {
            Ace.Create(AcePrincipal.User(Guid.NewGuid()), NodeActionCatalog.ParseMany(request.Allow), NodeActionCatalog.ParseMany(request.Deny));
        }
        catch (AuthorizationDomainException error)
        {
            return (null, error.Code);
        }

        var repeated = request.Allow.Distinct().Count() != request.Allow.Count || request.Deny.Distinct().Count() != request.Deny.Count;
        return repeated ? (null, AclErrors.InvalidAction) : (request, null);
    }

    private static List<string>? Strings(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String)
            ? value.EnumerateArray().Select(v => v.GetString()!).ToList()
            : null;

    private async Task<Principal?> ResolveAsync(Parameters request, CancellationToken ct)
    {
        if (request.Type == UserType)
        {
            for (var skip = 0; ; skip += Page)
            {
                var users = await identity.ListUsersAsync(new IdentityUserFilter(Skip: skip, Take: Page), ct);
                var user = users.FirstOrDefault(u => string.Equals(u.UserName, request.Name, StringComparison.OrdinalIgnoreCase));
                if (user is not null)
                    return new Principal(user.Id, user.UserName, user.DisplayName, null);
                if (users.Count < Page)
                    return null;
            }
        }

        string? cursor = null;
        do
        {
            var page = await groups.ListAsync(new GroupQuery(null, new PageRequest(cursor, 100), request.Name), ct);
            var group = page.Items.FirstOrDefault(g => string.Equals(g.Name, request.Name, StringComparison.OrdinalIgnoreCase));
            if (group is not null)
                return new Principal(group.Id, group.Name, group.Name, group.MemberCount);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return null;
    }

    private async Task<string?> ReadableNodeAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct)
    {
        if (await authorization.AuthorizeAsync(principal, DeviceCloud.Authorization.Contracts.NodeActions.Read, nodeId, ct) is AuthorizationDecision.Denied)
            return null;
        var names = await storage.GetNodeNamesAsync([nodeId], ct);
        return names.TryGetValue(nodeId, out var name) ? name : null;
    }

    private async Task<bool> MaySeeAclAsync(CurrentPrincipal approver, Guid nodeId, CancellationToken ct) =>
        await authorization.AuthorizeAsync(approver, DeviceCloud.Authorization.Contracts.NodeActions.Share, nodeId, ct) is AuthorizationDecision.Allowed;

    private async Task<long> VersionAsync(Guid nodeId, CancellationToken ct) => (await acls.GetAsync(nodeId, ct))?.Version ?? 0;

    private static JsonElement Fingerprint(Guid nodeId, long aclVersion) => JsonSerializer.SerializeToElement(new { nodeId, aclVersion });

    private static ApprovalView View(object content, Guid? principalId)
    {
        var json = JsonSerializer.SerializeToElement(content);
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { json, principalId })));
        return new ApprovalView(json, hash);
    }

    private static AcePrincipal Reference(string type, Guid id) => type == GroupType ? AcePrincipal.Group(id) : AcePrincipal.User(id);

    private static string Noun(string type) => type == GroupType ? "grupo" : "usuario";

    private static NodeActions ParsedMask(IReadOnlyList<string> names) => names.Count == 0 ? default : NodeActionCatalog.ParseMany(names);

    /// <summary>The ids of the catalogue, which the PWA names and highlights, in the order of the labels.</summary>
    private static string[] Actions(NodeActions mask)
    {
        var names = NodeActionCatalog.NamesOf(mask).ToHashSet(StringComparer.Ordinal);
        return [.. Labels.Where(l => names.Contains(l.Action)).Select(l => l.Action)];
    }

    private static void Warn(List<string> warnings, NodeActions allow)
    {
        if (allow.HasFlag(NodeActions.Share))
            warnings.Add("Podrá compartirlo con otras personas.");
        if (allow.HasFlag(NodeActions.Admin))
            warnings.Add("Podrá administrar los permisos.");
    }

    private static string Join(IEnumerable<string> names)
    {
        var set = names.ToHashSet(StringComparer.Ordinal);
        var labels = Labels.Where(l => set.Contains(l.Action)).Select(l => l.Label).ToList();
        return labels.Count <= 1 ? string.Concat(labels) : $"{string.Join(", ", labels[..^1])} y {labels[^1]}";
    }

    private static string Describe(NodeActions allow, NodeActions deny)
    {
        string List(NodeActions mask)
        {
            var names = NodeActionCatalog.NamesOf(mask).ToHashSet(StringComparer.Ordinal);
            return string.Join(", ", Labels.Where(l => names.Contains(l.Action)).Select(l => l.Label));
        }

        var parts = new List<string>();
        if (allow != default)
            parts.Add($"Permite: {List(allow)}");
        if (deny != default)
            parts.Add($"Deniega: {List(deny)}");
        return parts.Count == 0 ? "Ninguno" : string.Join(". ", parts);
    }

    private string Summary(Parameters request, string who, string folder)
    {
        if (Removes)
            return $"Quitar a {who} sus permisos sobre {folder}";
        if (request.Allow.Count == 0)
            return $"Denegar a {who} los permisos {Join(request.Deny)} sobre {folder}";
        var denied = request.Deny.Count == 0 ? "" : $" y denegarle {Join(request.Deny)}";
        return $"Dar a {who} los permisos {Join(request.Allow)}{denied} sobre {folder}";
    }
}

public sealed class SetAceApproval(IStorageQueries storage, IIdentityQueries identity, IAuthorizationService authorization,
    INodeAclRepository acls, IGroupRepository groups, AclService useCases)
    : AceApproval(storage, identity, authorization, acls, groups, useCases)
{
    public override string Operation => "authorization.set_ace";

    protected override bool Removes => false;
}

public sealed class RemoveAceApproval(IStorageQueries storage, IIdentityQueries identity, IAuthorizationService authorization,
    INodeAclRepository acls, IGroupRepository groups, AclService useCases)
    : AceApproval(storage, identity, authorization, acls, groups, useCases)
{
    public override string Operation => "authorization.remove_ace";

    protected override bool Removes => true;
}

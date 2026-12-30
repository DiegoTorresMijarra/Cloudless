using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Application.Tokens;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using DeviceCloud.Storage.Contracts;
using TokenScope = DeviceCloud.Identity.Domain.TokenScope;

namespace DeviceCloud.Identity.Application.Approvals;

/// <summary>
/// Issue 0288: <c>identity.issue_token</c> (mcp.md 4.5). The AI asks only for what its own credential already has; the person who
/// approves issues the Token with <see cref="IssueToken"/> and is the only one who sees the secret.
/// </summary>
public sealed class IssueTokenApproval(IssueToken issue, ISecretGenerator secrets, IIdentitySettings settings,
    IAuthorizationService authorization, IStorageQueries storage, TimeProvider clock) : IApprovalOperation
{
    private const string ApiKeyWarning =
        "Esta API key valdrá en la API REST, donde nada pide confirmación; no vale en MCP.";

    private const string NoOutOfBandWarning =
        "Este Token podrá confirmar operaciones destructivas en la conversación, sin pasar por la PWA.";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private sealed record Parameters(string? Name, string? Kind, IReadOnlyList<string>? ScopeNodeIds,
        IReadOnlyList<string>? ScopeActions, DateTimeOffset? ExpiresAt, bool? RequireOutOfBandApproval);

    private sealed record Request(string Name, TokenKind Kind, TokenScope Scope, DateTimeOffset ExpiresAt, bool OutOfBand)
    {
        /// <summary>An AI Token that will confirm destructive operations inside the conversation.</summary>
        public bool SkipsTheApproval => Kind == TokenKind.Ai && !OutOfBand;

        public string KindName => IssueToken.KindName(Kind);
    }

    public string Operation => "identity.issue_token";
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;
    public bool RequiresReauthentication => true;

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        var (request, error) = Parse(parameters);
        if (request is null) return new ApprovalPreparation.Rejected(error!);

        var allowed = requester.Scope?.ScopeActions ?? [];
        if (request.Scope.ScopeActions.Any(a => !allowed.Contains(a.Value)))
            return new ApprovalPreparation.Rejected(IdentityErrorCodes.ScopeExceedsRequester);

        // A grant of an OAuth client does not expire: what caps it is the longest Token anybody may issue (identity.md 15.4).
        var now = clock.GetUtcNow();
        var maxLifetime = settings.Current.ApiTokenMaxLifetime;
        if (request.ExpiresAt > (requester.CredentialExpiresAt ?? now + maxLifetime))
            return new ApprovalPreparation.Rejected(IdentityErrorCodes.ExpirationExceedsRequester);

        foreach (var node in request.Scope.ScopeNodeIds)
            if (await authorization.AuthorizeAsync(requester, NodeActions.Read, node, ct) is AuthorizationDecision.Denied)
                return new ApprovalPreparation.Rejected(IdentityErrorCodes.NodeNotFound);

        // The rules of the domain (name, expiry) before anybody is asked to approve; the secret made here is thrown away.
        try
        {
            var dry = secrets.NewToken(request.Kind);
            Token.Issue(TokenId.New(), new UserId(requester.UserId), request.Kind, request.Name, dry.Prefix, dry.Hash, request.Scope,
                now, request.ExpiresAt, maxLifetime);
        }
        catch (IdentityDomainException e)
        {
            return new ApprovalPreparation.Rejected(e.Code);
        }

        var summary = request.Kind == TokenKind.Ai
            ? $"Emitir un Token de IA para {request.Scope.ScopeNodeIds.Count} carpeta(s)."
              + (request.SkipsTheApproval ? $" {NoOutOfBandWarning}" : "")
            : $"Emitir una API key para {request.Scope.ScopeNodeIds.Count} carpeta(s). {ApiKeyWarning}";
        return new ApprovalPreparation.Ok(request.Scope.ScopeNodeIds, await FingerprintAsync(parameters, ct), summary,
            JsonSerializer.SerializeToElement(new[] { new { label = "Nombre", value = DisplayText.Clean(request.Name) } }));
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        var request = Parse(parameters).Request!;
        var targets = new List<object>();
        foreach (var node in request.Scope.ScopeNodeIds)
        {
            var path = await PathOfAsync(approver, node, ct);
            targets.Add(new { role = "target", kind = "folder", name = path[(path.LastIndexOf('/') + 1)..], path });
        }

        var details = new List<object>
        {
            new { label = "Tipo", value = request.Kind == TokenKind.Ai ? "Token de IA" : "API key" },
            new { label = "Acciones", value = string.Join(", ", request.Scope.ScopeActions.Select(a => a.Value)) },
            new { label = "Caduca", value = request.ExpiresAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) },
        };
        if (request.Kind == TokenKind.Ai)
            details.Add(new { label = "Aprobación fuera de banda", value = request.OutOfBand ? "activada" : "desactivada" });
        string[] warnings = request.Kind == TokenKind.ApiKey ? [ApiKeyWarning] : request.SkipsTheApproval ? [NoOutOfBandWarning] : [];

        var content = JsonSerializer.SerializeToElement(new { targets, details, warnings });
        return new ApprovalView(content, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content))));
    }

    /// <summary>Where each folder is: moving one of them changes what the Token would reach.</summary>
    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        var folders = new List<object>();
        foreach (var node in Parse(parameters).Request?.Scope.ScopeNodeIds ?? [])
            folders.Add(new { id = node, ancestors = await storage.GetAncestorIdsAsync(node, ct) });
        return JsonSerializer.SerializeToElement(folders);
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        var (request, error) = Parse(parameters);
        if (request is null) return new ApprovalExecution.Failed(error!);

        var result = await issue.ExecuteAsync(new IssueTokenCommand(approver.UserId, request.Name, request.KindName,
            [.. request.Scope.ScopeNodeIds.Select(id => id.ToString())], [.. request.Scope.ScopeActions.Select(a => a.Value)],
            request.ExpiresAt, SourceAddress: null) { RequireOutOfBandApproval = request.OutOfBand }, ct);
        if (result.Token is not { } token) return new ApprovalExecution.Failed(result.ErrorCode!);

        return new ApprovalExecution.Succeeded(
            JsonSerializer.SerializeToElement(new { tokenId = token.Id, prefix = token.Prefix, kind = token.Kind, expiresAt = token.ExpiresAt }),
            JsonSerializer.SerializeToElement(new { secret = token.Secret }));
    }

    /// <summary>The shape of the parameters and the rules of the scope; an AI that does not say which kind gets an AI Token.</summary>
    private static (Request? Request, string? Error) Parse(JsonElement json)
    {
        Parameters? p;
        try
        {
            p = json.Deserialize<Parameters>(Strict);
        }
        catch (JsonException)
        {
            p = null;
        }
        if (p is not { Name: not null, ScopeNodeIds: not null, ScopeActions: not null })
            return (null, IdentityErrorCodes.InvalidRequest);

        TokenKind kind;
        switch (p.Kind)
        {
            case null or "ai": kind = TokenKind.Ai; break;
            case "api_key": kind = TokenKind.ApiKey; break;
            default: return (null, IdentityErrorCodes.InvalidTokenKind);
        }

        var nodes = new List<Guid>();
        foreach (var value in p.ScopeNodeIds)
        {
            if (!Guid.TryParse(value, out var id) || id == Guid.Empty) return (null, IdentityErrorCodes.InvalidScope);
            nodes.Add(id);
        }
        if (nodes.Count == 0) return (null, IdentityErrorCodes.InvalidScope);

        TokenScope scope;
        try
        {
            scope = TokenScope.Create(nodes, p.ScopeActions);
        }
        catch (IdentityDomainException e)
        {
            return (null, e.Code);
        }
        return p.ExpiresAt is { } expiresAt
            ? (new Request(p.Name, kind, scope, expiresAt, p.RequireOutOfBandApproval ?? true), null)
            : (null, DomainErrorCodes.ExpirationRequired);
    }

    /// <summary>Root first; each run of folders the approver cannot read is one <c>…</c> (storage.md 12.2).</summary>
    private async Task<string> PathOfAsync(CurrentPrincipal approver, Guid nodeId, CancellationToken ct)
    {
        var chain = (await storage.GetAncestorIdsAsync(nodeId, ct)).Reverse().ToList();
        if (chain.Count == 0) chain.Add(nodeId);
        var names = await storage.GetNodeNamesAsync(chain, ct);
        var parts = new List<string>();
        foreach (var id in chain)
        {
            var readable = await authorization.AuthorizeAsync(approver, NodeActions.Read, id, ct) is AuthorizationDecision.Allowed;
            var part = readable && names.TryGetValue(id, out var name) ? DisplayText.Clean(name) : "…";
            if (part != "…" || parts is [] || parts[^1] != "…") parts.Add(part);
        }
        return string.Join('/', parts);
    }
}

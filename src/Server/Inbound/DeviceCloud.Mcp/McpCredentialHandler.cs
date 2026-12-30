using System.Diagnostics.Metrics;
using System.Security.Claims;
using System.Text.Encodings.Web;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Mcp;

internal sealed class McpCredentialOptions : AuthenticationSchemeOptions
{
    /// <summary>The scheme that validates the server's credentials. Never the default one, which could be this very scheme.</summary>
    public string ApiScheme { get; set; } = "";

    public override void Validate()
    {
        if (ApiScheme.Length == 0 || ApiScheme == McpAdapter.PolicyName)
            throw new InvalidOperationException("The MCP credential needs the authentication scheme of the API.");
    }
}

/// <summary>
/// The credential of <c>/mcp</c> (mcp.md 3): an ai Token or an OAuth access token for this resource, in one well formed
/// <c>Authorization</c> header. The server's own schemes validate it; this one decides what the resource answers and audits.
/// </summary>
internal sealed class McpCredentialHandler(IOptionsMonitor<McpCredentialOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IMeterFactory meters)
    : AuthenticationHandler<McpCredentialOptions>(options, logger, encoder)
{
    private const string AccessDenied = McpAuditActions.AccessDenied;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var headers = Request.Headers.Authorization;
        if (headers.Count != 1 || headers[0]!.Split(' ') is not [var scheme, { Length: > 0 }]
            || !scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var inner = await Context.AuthenticateAsync(Options.ApiScheme);
        if (inner.Principal is not { } principal || !IsAllowed(principal))
            return AuthenticateResult.Fail("The credential is not valid for the MCP resource.");
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    // A second look at what the validators already require: nothing else than an AI gets in.
    private static bool IsAllowed(ClaimsPrincipal principal) => principal.FindFirst(IdentityClaims.Kind)?.Value switch
    {
        IdentityClaims.KindOAuthClient => true,
        IdentityClaims.KindToken => principal.FindFirst(IdentityClaims.TokenKind)?.Value == nameof(TokenCredentialKind.Ai),
        _ => false,
    };

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var settings = Context.RequestServices.GetRequiredService<IIdentitySettings>().Current;
        var presented = Request.Headers.Authorization.Any(value => !string.IsNullOrWhiteSpace(value));
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer realm=\"mcp\", scope=\"dc.mcp\", "
            + $"resource_metadata=\"{McpAddresses.Metadata(Request, settings)}\""
            + (presented ? ", error=\"invalid_token\"" : "");
        var rejected = meters.Create(McpAdapter.MeterName).CreateCounter<long>("devicecloud.mcp.rejected_credentials");
        if (!presented)
        {
            rejected.Add(1, new KeyValuePair<string, object?>("reason", "missing")); // discovery, not an attempt: counted, not audited
            return;
        }

        var refusal = Context.Items[typeof(McpRefusal)] as McpRefusal ?? new McpRefusal(McpRefusal.InvalidToken);
        var who = refusal switch
        {
            { TokenId: { } token } => AuditPrincipal.Token(token, refusal.UserId),
            { UserId: { } user } => AuditPrincipal.User(user),
            _ => AuditPrincipal.Anonymous,
        };
        rejected.Add(1, new KeyValuePair<string, object?>("reason", refusal.Reason));
        await Context.RequestServices.GetRequiredService<IAuditLog>().RecordAsync(new AuditRecord(TimeProvider.GetUtcNow(), who, AccessDenied,
            AuditOutcome.Denied, null, null, new Dictionary<string, string> { ["reason"] = refusal.Reason },
            Context.Connection.RemoteIpAddress?.ToString()), CancellationToken.None);
    }
}

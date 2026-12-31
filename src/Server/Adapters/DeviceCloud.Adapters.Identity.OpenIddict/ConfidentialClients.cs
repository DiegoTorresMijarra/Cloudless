using DeviceCloud.Identity.Application.Clients;
using Microsoft.AspNetCore;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// The server has no client credentials flow, so it would answer <c>unsupported_grant_type</c>; a confidential client that asks
/// for a grant it does not have is told <c>unauthorized_client</c> (identity.md 15.9).
/// </summary>
public sealed class RefuseOtherGrantsOfConfidentialClients(IOpenIddictApplicationManager applications)
    : IOpenIddictServerHandler<ValidateTokenRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ValidateTokenRequestContext>()
            .UseScopedHandler<RefuseOtherGrantsOfConfidentialClients>()
            // Before the built-in check of the grant type, the first one of the pipeline.
            .SetOrder(int.MinValue + 50_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(ValidateTokenRequestContext context)
    {
        if (context.Request.IsAuthorizationCodeGrantType() || context.Request.IsRefreshTokenGrantType() ||
            context.Request.GrantType is not { Length: > 0 } grantType || context.ClientId is not { Length: > 0 } clientId)
            return;

        if (await applications.FindByClientIdAsync(clientId, context.CancellationToken) is { } application &&
            await applications.HasClientTypeAsync(application, ClientTypes.Confidential, context.CancellationToken) &&
            !await applications.HasPermissionAsync(application, Permissions.Prefixes.GrantType + grantType, context.CancellationToken) &&
            // Only to who proves to be the client.
            context.ClientSecret is { Length: > 0 } secret &&
            await applications.ValidateClientSecretAsync(application, secret, context.CancellationToken))
            context.Reject(Errors.UnauthorizedClient, "The client may only use the authorization code and refresh token grants.");
    }
}

/// <summary>Audits every <c>invalid_client</c> answered by the token and revocation endpoints.</summary>
public sealed class AuditClientAuthenticationFailure(RecordClientAuthenticationFailure record)
    : IOpenIddictServerHandler<ApplyTokenResponseContext>, IOpenIddictServerHandler<ApplyRevocationResponseContext>
{
    public static OpenIddictServerHandlerDescriptor TokenDescriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ApplyTokenResponseContext>()
            .UseScopedHandler<AuditClientAuthenticationFailure>()
            // Before the response is written.
            .SetOrder(int.MinValue + 1_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public static OpenIddictServerHandlerDescriptor RevocationDescriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ApplyRevocationResponseContext>()
            .UseScopedHandler<AuditClientAuthenticationFailure>()
            // Before the response is written.
            .SetOrder(int.MinValue + 1_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(ApplyTokenResponseContext context) => RecordAsync(context.Transaction, context.Error);

    public ValueTask HandleAsync(ApplyRevocationResponseContext context) => RecordAsync(context.Transaction, context.Error);

    private async ValueTask RecordAsync(OpenIddictServerTransaction transaction, string? error)
    {
        if (error == Errors.InvalidClient)
            await record.ExecuteAsync(transaction.Request?.ClientId,
                transaction.GetHttpRequest()?.HttpContext.Connection.RemoteIpAddress?.ToString());
    }
}

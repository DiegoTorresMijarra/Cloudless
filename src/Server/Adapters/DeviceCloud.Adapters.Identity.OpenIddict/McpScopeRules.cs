using DeviceCloud.Identity.Application.Clients;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// <c>dc.mcp</c> is only for third parties and never together with <c>dc.api</c>. Checked before the scope permissions of the
/// client, which would answer the same request with <c>invalid_request</c> (no client can hold both).
/// </summary>
internal sealed class McpScopeRules : IOpenIddictServerHandler<ValidateAuthorizationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor.CreateBuilder<ValidateAuthorizationRequestContext>()
            .UseSingletonHandler<McpScopeRules>()
            .SetOrder(OpenIddictServerHandlers.Authentication.ValidateScopePermissions.Descriptor.Order - 1)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(ValidateAuthorizationRequestContext context)
    {
        var scopes = context.Request.GetScopes();
        if (scopes.Contains(McpResources.Scope)
            && (scopes.Contains(FirstPartyClients.ApiScope) || context.ClientId is FirstPartyClients.Pwa or FirstPartyClients.Android))
            context.Reject(Errors.InvalidScope, "dc.mcp cannot be requested by this client or together with dc.api.");
        return ValueTask.CompletedTask;
    }
}

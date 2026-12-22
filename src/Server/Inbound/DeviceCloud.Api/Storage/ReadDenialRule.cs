using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Api.Storage;

/// <summary>
/// The single point of the <c>404</c> rule (Q90, storage.md §12.2): a denied action on a Node the caller cannot even read answers as if the Node did
/// not exist. <c>read</c> is only evaluated when there is a denial; the audit of the denial, with its real reason, was already written.
/// </summary>
public static class ReadDenialRule
{
    public static async Task<string> TranslateAsync(string code, CurrentPrincipal principal, Guid nodeId, string notFoundCode,
        IAuthorizationService authorization, CancellationToken ct)
    {
        if (code != DeniedCode)
            return code;
        return await authorization.AuthorizeAsync(principal, NodeActions.Read, nodeId, ct) is AuthorizationDecision.Denied ? notFoundCode : code;
    }

    public const string DeniedCode = "node_action_denied";
}

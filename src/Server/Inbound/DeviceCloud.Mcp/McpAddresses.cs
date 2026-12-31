using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Settings;
using Microsoft.AspNetCore.Http;

namespace DeviceCloud.Mcp;

/// <summary>The public names of the MCP resource (identity.md 15.3, RFC 9728).</summary>
internal static class McpAddresses
{
    public const string MetadataPath = McpResourceEndpoint.MetadataPath;

    /// <summary>
    /// <c>{PublicUrl}/mcp</c> of the origin the request came through, if it is a configured one; else of the canonical URL, so that a
    /// forged <c>Host</c> is never repeated back.
    /// </summary>
    public static string Resource(HttpRequest request, IdentitySettingsSnapshot settings) =>
        McpResources.Match($"{request.Scheme}://{request.Host.Value}{request.PathBase.Value}{McpAdapter.Path}", settings.PublicUrls)
        ?? McpResources.Match(settings.CanonicalPublicUrl + McpAdapter.Path, settings.PublicUrls)!;

    public static string Metadata(HttpRequest request, IdentitySettingsSnapshot settings) =>
        Resource(request, settings)[..^McpAdapter.Path.Length] + MetadataPath;
}

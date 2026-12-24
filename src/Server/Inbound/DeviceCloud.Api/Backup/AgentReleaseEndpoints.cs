using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Releases;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace DeviceCloud.Api.Backup;

/// <summary>Issue 0181 (backup.md 15.3). No <c>DeviceCloud-Protocol</c> header is required: an old agent must be able to update.</summary>
public static class AgentReleaseEndpoints
{
    internal const string Route = "/api/agent-releases";
    internal const string PackagesRoute = Route + "/packages";

    public static IEndpointRouteBuilder MapAgentReleaseEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet(Route, async (HttpContext http, GetAgentReleases useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var c = result.Value!;
                return Results.Json(new AgentReleaseCatalog(c.Version, c.PublishedAt,
                    c.Protocol is null ? null : new AgentReleaseProtocolDto(c.Protocol.Current, c.Protocol.Minimum),
                    [.. c.Packages.Select(p => new AgentPackageDto(p.Product, p.Os, p.Arch, p.Kind, p.FileName, p.Size, p.Sha256,
                        Url(p.FileName), Url(p.SignatureFileName),
                        p.AndroidVersionCode, p.AndroidMinSdk, p.SigningCertificateSha256))],
                    c.SigningPublicKey), ProtocolJson.Options);
            })
            .RequireCurrentPrincipal();

        routes.MapGet(PackagesRoute + "/{fileName}", async (string fileName, HttpContext http, DownloadAgentPackage useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), fileName, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.Stream(result.Value!.Content, "application/octet-stream", fileName,
                    entityTag: new EntityTagHeaderValue($"\"{result.Value.Sha256}\""), enableRangeProcessing: true);
            })
            .RequireCurrentPrincipal();
        return routes;
    }

    private static string Url(string fileName) => $"{PackagesRoute}/{Uri.EscapeDataString(fileName)}";

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}

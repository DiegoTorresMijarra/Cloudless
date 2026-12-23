using System.Text.Json;
using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Devices;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

/// <summary>Version of the backup protocol this server speaks (ADR-0031). Only version 1 exists.</summary>
public static class ProtocolVersions
{
    public const int Current = 1;
    public const int Minimum = 1;
    public static readonly IReadOnlyList<int> Supported = [1];
}

public static class ProtocolVersionExtensions
{
    private static readonly string[] Prefixes = ["/api/backup/device", "/api/backup/runs", "/api/uploads", "/uploads"];

    /// <summary>
    /// The version filter: a request of a Device Session on the protocol paths (<c>/api/backup/device</c>, <c>/api/backup/runs</c>,
    /// <c>/api/uploads</c>, <c>/uploads</c>; not <c>OPTIONS</c>) must carry a supported <c>DeviceCloud-Protocol</c>, or it gets
    /// <c>426 protocol_unsupported</c>. It must run after authentication; other Sessions (Pwa, Token) are never filtered.
    /// </summary>
    public static IApplicationBuilder UseBackupProtocolVersion(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (!HttpMethods.IsOptions(http.Request.Method) && IsProtocolPath(http.Request.Path)
            && CurrentPrincipalMapper.TryMap(http.User) is { Type: PrincipalType.Device, SessionKind: SessionKind.Device }
            && !IsSupported(http.Request.Headers[ProtocolHeaders.Protocol].ToString()))
        {
            var rejected = CurrentPrincipalMapper.TryMap(http.User)!;
            await http.RequestServices.GetRequiredService<RecordProtocolRejection>().ExecuteAsync(rejected,
                http.Request.Headers[ProtocolHeaders.Protocol].ToString(), http.Request.Headers[ProtocolHeaders.Agent].ToString(), http.RequestAborted);
            http.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            http.Response.Headers[ProtocolHeaders.ProtocolMin] = ProtocolVersions.Minimum.ToString();
            http.Response.Headers[ProtocolHeaders.ProtocolMax] = ProtocolVersions.Current.ToString();
            http.Response.Headers.Upgrade = $"DeviceCloud-Protocol/{ProtocolVersions.Current}";
            await http.Response.WriteAsJsonAsync(
                new ProtocolUnsupportedProblem(ProtocolErrorCodes.ProtocolUnsupported, ProtocolVersions.Minimum, ProtocolVersions.Current),
                ProtocolJson.Options, "application/json", http.RequestAborted);
            return;
        }
        await next(http);
    });

    private static bool IsProtocolPath(PathString path) =>
        Prefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsSupported(string header) =>
        int.TryParse(header, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
        && ProtocolVersions.Supported.Contains(version);
}

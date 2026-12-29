using DeviceCloud.Identity.Contracts;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Application.Setup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Setup;

/// <summary>REST contract of identity.md 10.1 for the first-start wizard. Property names are camelCase on the wire.</summary>
public sealed record SetupStatusResponse(bool SetupRequired);

public sealed record CompleteSetupRequest(string? InstallationCode, string? UserName, string? DisplayName, string? Password);

public sealed record CompleteSetupResponse(Guid UserId);

/// <summary>Per-address request limit shared by login, token, invitations and setup (identity.md 8 and 9).</summary>
public static class RateLimiting
{
    public const string SetupPolicy = "setup";
    public const string LoginPolicy = "login";
    /// <summary>Its own partition with the login figure: asking for proofs never limits the login (issue 0311).</summary>
    public const string ReauthenticatePolicy = "reauthenticate";
    public const string InvitationsPolicy = "invitations";

    /// <summary>/connect/token: the redemption of a Device link code is public, so every request to the token endpoint counts per address.</summary>
    public const string TokenPolicy = "token";

    /// <summary>IPv4 whole; IPv6 grouped by /64 (same grouping as the lockout by source address, issue 0073).</summary>
    public static string PartitionKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString() + "/64";
    }

    public static IServiceCollection AddDeviceCloudRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            foreach (var policy in new[] { SetupPolicy, LoginPolicy, InvitationsPolicy, TokenPolicy, ReauthenticatePolicy })
                options.AddPolicy(policy, context =>
                {
                    // The limit is read on every new partition, so a change of RateLimitPerMinute applies to new windows.
                    var limit = context.RequestServices.GetRequiredService<IIdentitySettings>().Current.RateLimitPerMinute;
                    // The replenishment timer is created without the request's ExecutionContext, or it would keep the Host reachable after it is disposed.
                    return RateLimitPartition.Get(PartitionKey(context.Connection.RemoteIpAddress), _ =>
                    {
                        using (ExecutionContext.SuppressFlow())
                            return new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limit,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                                AutoReplenishment = true,
                            });
                    });
                });
            options.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await context.HttpContext.Response.WriteAsJsonAsync(new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "Too many requests",
                    Extensions = { ["code"] = "rate_limited" },
                }, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", ct);
            };
        });
}

public static class SetupEndpoints
{
    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/setup/status", async (GetSetupStatus useCase, CancellationToken ct) =>
            Results.Ok(new SetupStatusResponse((await useCase.ExecuteAsync(ct)).SetupRequired)));

        routes.MapPost("/api/setup", async (CompleteSetupRequest request, CompleteSetup useCase, HttpContext http, CancellationToken ct) =>
        {
            var command = new CompleteSetupCommand(request.InstallationCode, request.UserName, request.DisplayName, request.Password,
                http.Connection.RemoteIpAddress?.ToString());
            var result = await useCase.ExecuteAsync(command, ct);
            if (result.Succeeded)
                return Results.Created("/api/setup/status", new CompleteSetupResponse(result.UserId!.Value));

            var (status, title) = result.ErrorCode switch
            {
                IdentityErrorCodes.SetupAlreadyCompleted => (StatusCodes.Status409Conflict, "The first start was already completed"),
                IdentityErrorCodes.InstallationCodeInvalid => (StatusCodes.Status403Forbidden, "The installation code is not valid"),
                IdentityErrorCodes.PasswordPolicyViolation => (StatusCodes.Status400BadRequest, "The password does not meet the policy"),
                _ => (StatusCodes.Status400BadRequest, "The request is not valid"),
            };
            var extensions = new Dictionary<string, object?> { ["code"] = result.ErrorCode };
            if (result.Reasons.Count > 0) extensions["reasons"] = result.Reasons;
            return Results.Problem(statusCode: status, title: title, extensions: extensions);
        }).RequireRateLimiting(RateLimiting.SetupPolicy);

        return routes;
    }
}

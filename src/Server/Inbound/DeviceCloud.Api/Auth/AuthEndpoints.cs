using System.Security.Claims;
using DeviceCloud.Api.Security;
using DeviceCloud.Api.Setup;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain.Errors;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Auth;

/// <summary>Body of <c>POST /api/auth/login</c>. Property names are camelCase on the wire.</summary>
public sealed record LoginRequest(string? UserName, string? Password);

/// <summary>Body of <c>GET /api/me</c> (identity.md 10.1).</summary>
public sealed record MeResponse(Guid Id, string UserName, string DisplayName, string Role, string PrincipalType);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        // The password is checked here and the result is a short-lived cookie that only /connect/authorize understands.
        routes.MapPost("/api/auth/login", async (LoginRequest request, SignInWithPassword useCase, HttpContext http, CancellationToken ct) =>
        {
            var signIn = await useCase.ExecuteAsync(request.UserName, request.Password, http.Connection.RemoteIpAddress?.ToString(), ct);
            if (signIn is null)
                return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The credentials are not valid",
                    extensions: new Dictionary<string, object?> { ["code"] = IdentityErrorCodes.InvalidCredentials });

            var identity = new ClaimsIdentity(
            [
                new Claim(IdentityClaims.Subject, signIn.UserId.ToString()),
                new Claim(IdentityClaims.Role, signIn.Role),
                new Claim(IdentityClaims.Kind, IdentityClaims.KindPwa),
                new Claim(IdentityClaims.SecurityStamp, signIn.SecurityStamp),
            ], IdentityAuthentication.LoginCookieScheme);
            await http.SignInAsync(IdentityAuthentication.LoginCookieScheme, new ClaimsPrincipal(identity), new AuthenticationProperties
            {
                IsPersistent = true,
                ExpiresUtc = DateTimeOffset.UtcNow + IdentityAuthentication.LoginCookieLifetime,
                AllowRefresh = false,
            });
            return Results.NoContent();
        }).RequireRateLimiting(RateLimiting.LoginPolicy).AllowAnonymous();

        routes.MapGet("/api/me", async (ICurrentPrincipalAccessor accessor, GetCurrentUser useCase, CancellationToken ct) =>
        {
            var principal = accessor.Current!;
            var user = await useCase.ExecuteAsync(principal.UserId, ct);
            return user is null
                ? Results.Unauthorized()
                : Results.Ok(new MeResponse(user.Id, user.UserName, user.DisplayName, user.Role,
                    principal.Type.ToString().ToLowerInvariant()));
        }).RequireCurrentPrincipal();

        return routes;
    }
}

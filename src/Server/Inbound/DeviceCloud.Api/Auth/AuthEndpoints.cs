using System.Security.Claims;
using DeviceCloud.Api.Security;
using DeviceCloud.Api.Setup;
using DeviceCloud.Api.Admin;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Reauthentication;
using DeviceCloud.Identity.Application.Sessions;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Auth;

/// <summary>Body of <c>POST /api/auth/login</c>. Property names are camelCase on the wire.</summary>
public sealed record LoginRequest(string? UserName, string? Password);

/// <summary>Body of <c>POST /api/me/password</c>.</summary>
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>Body of <c>POST /api/auth/reauthenticate</c>.</summary>
public sealed record ReauthenticateRequest(string? Password, string? Purpose, string? TargetId);

/// <summary>Answer of <c>POST /api/auth/reauthenticate</c>.</summary>
public sealed record ReauthenticateResponse(string ReauthProof, DateTimeOffset ExpiresAt);

/// <summary>Body of <c>GET /api/me</c> (identity.md 10.1).</summary>
public sealed record MeResponse(Guid Id, string UserName, string DisplayName, string Role, string PrincipalType, MeScopeResponse? Scope = null);

/// <summary>What a Token reaches; only present when <c>principalType</c> is <c>token</c>.</summary>
public sealed record MeScopeResponse(IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions);

/// <summary>An element of <c>GET /api/me/sessions</c> (identity.md 10.1). <c>Kind</c> is <c>pwa</c>, <c>device</c> or <c>oauth_client</c>.</summary>
public sealed record SessionResponse(Guid Id, string Kind, string ClientId, Guid? DeviceId, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, bool Current);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        // The password is checked here and the result is a short-lived cookie that only /connect/authorize understands.
        routes.MapPost("/api/auth/login", async (LoginRequest request, SignInWithPassword useCase, TimeProvider clock, HttpContext http, CancellationToken ct) =>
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
                new Claim(IdentityClaims.CredentialVersion, signIn.CredentialVersion),
            ], IdentityAuthentication.LoginCookieScheme);
            await http.SignInAsync(IdentityAuthentication.LoginCookieScheme, new ClaimsPrincipal(identity), new AuthenticationProperties
            {
                IsPersistent = true,
                ExpiresUtc = clock.GetUtcNow() + IdentityAuthentication.LoginCookieLifetime,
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
                    principal.Type.ToString().ToLowerInvariant(),
                    principal.Scope is { } scope ? new MeScopeResponse(scope.ScopeNodeIds, scope.ScopeActions) : null));
        }).RequireCurrentPrincipal();

        routes.MapGet("/api/me/sessions", async (ICurrentPrincipalAccessor accessor, ListOwnSessions useCase, CancellationToken ct) =>
        {
            var principal = accessor.Current!;
            var sessions = await useCase.ExecuteAsync(principal.UserId, principal.SessionId, ct);
            return Results.Ok(sessions.Select(s => new SessionResponse(s.Id, s.Kind, s.ClientId, s.DeviceId, s.CreatedAt, s.LastUsedAt, s.Current)));
        }).RequireInteractiveSession("session.list");

        routes.MapDelete("/api/me/sessions/{id:guid}", async (Guid id, ICurrentPrincipalAccessor accessor, RevokeOwnSession useCase, HttpContext http, CancellationToken ct) =>
        {
            var found = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return found
                ? Results.NoContent()
                : Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "The session does not exist",
                    extensions: new Dictionary<string, object?> { ["code"] = IdentityErrorCodes.SessionNotFound });
        }).RequireInteractiveSession("session.revoke");

        routes.MapPost("/api/me/password", async (ChangePasswordRequest request, ICurrentPrincipalAccessor accessor, ChangeOwnPassword useCase, HttpContext http, CancellationToken ct) =>
        {
            var principal = accessor.Current!;
            var result = await useCase.ExecuteAsync(principal.UserId, principal.SessionId, request.CurrentPassword, request.NewPassword,
                http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode, reasons: result.Reasons);
        }).RequireInteractiveSession("password.change");

        // A fresh proof that the user is in front of the screen (ADR-0037). Only a Bearer of a Pwa Session: the login cookie is ignored.
        routes.MapPost("/api/auth/reauthenticate", async (ReauthenticateRequest request, ICurrentPrincipalAccessor accessor, Reauthenticate useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!, request.Password, request.Purpose,
                Guid.TryParse(request.TargetId, out var targetId) ? targetId : null, http.Connection.RemoteIpAddress?.ToString(), ct);
            if (result.ErrorCode == IdentityErrorCodes.AccountLocked)
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The account is locked",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = result.ErrorCode,
                        ["retryAfterSeconds"] = result.RetryAfterSeconds,
                    });
            if (!result.Succeeded)
                return ProblemResults.From(result.ErrorCode);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new ReauthenticateResponse(result.Proof!, result.ExpiresAt!.Value));
        }).RequireInteractiveSession("session.reauthenticate").RequireRateLimiting(RateLimiting.ReauthenticatePolicy);

        // Closes the current Session (its refresh and access tokens) and the login cookie of the browser.
        routes.MapPost("/api/auth/logout", async (ICurrentPrincipalAccessor accessor, Logout useCase, HttpContext http, CancellationToken ct) =>
        {
            var principal = accessor.Current!;
            if (principal.SessionId is { } session)
                await useCase.ExecuteAsync(principal.UserId, session, http.Connection.RemoteIpAddress?.ToString(), ct);
            await http.SignOutAsync(IdentityAuthentication.LoginCookieScheme);
            return Results.NoContent();
        }).RequireInteractiveSession("session.logout");

        routes.MapSecurityNotices();

        return routes;
    }
}

using System.Globalization;
using System.Text.Json;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Settings;

/// <summary>The business settings (settings.md 9). Superadmin in a Pwa Session only.</summary>
public static class SettingsEndpoints
{
    private const string Route = "/api/admin/settings";

    public static IEndpointRouteBuilder MapSettingsApi(this IEndpointRouteBuilder routes)
    {
        // Without a database the module is not registered (see AddSettingsModule).
        if (string.IsNullOrWhiteSpace(routes.ServiceProvider.GetRequiredService<IConfiguration>().GetConnectionString("DeviceCloud")))
            return routes;

        routes.MapGet(Route, async (HttpContext http, ListSettings useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), Address(http), ct);
                return result.IsOk ? Results.Json(result.Value!.Select(ToDto).ToList()) : Problem(result.Code!);
            })
            .RequireSettingsAccess("settings.list");

        routes.MapPut(Route + "/{key}", async (string key, HttpContext http, UpdateSetting useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), key, await ValueAsync(http, ct), IfMatch(http), Address(http), ct);
                if (!result.IsOk) return Problem(result.Code!, result.Errors, result.CurrentJson);
                SetETag(http, result.Value!.Version);
                return Results.Json(new { version = result.Value.Version });
            })
            .RequireSettingsAccess("settings.update");

        routes.MapPost(Route + "/{key}/reset", async (string key, HttpContext http, ResetSetting useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), key, IfMatch(http), Address(http), ct);
                if (!result.IsOk) return Problem(result.Code!, result.Errors, result.CurrentJson);
                SetETag(http, result.Value!.Version);
                return Results.Json(new { version = result.Value.Version, value = Json(result.Value.ValueJson), source = result.Value.Source });
            })
            .RequireSettingsAccess("settings.reset");

        return routes;
    }

    private static TBuilder RequireSettingsAccess<TBuilder>(this TBuilder builder, string operation) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireCurrentPrincipal();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current;
            if (principal is null)
                return Results.Unauthorized();

            var code = await http.RequestServices.GetRequiredService<SettingsAccess>()
                .CheckAsync(principal, operation, Address(http), http.RequestAborted);
            return code is null ? await next(context) : Problem(code);
        });
        return builder;
    }

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    // The text of the property "value"; null (rejected as a wrong type) if the body is not a JSON object that carries it.
    private static async Task<string?> ValueAsync(HttpContext http, CancellationToken ct)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("value", out var value)
                ? value.GetRawText()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Null when absent or "*"; -1, which never matches a Version, when it cannot be read.
    private static int? IfMatch(HttpContext http)
    {
        if (!http.Request.Headers.TryGetValue("If-Match", out var values) || values.Count == 0) return null;
        var raw = values.ToString().Trim();
        if (raw == "*") return null;
        if (raw.StartsWith("W/", StringComparison.Ordinal)) raw = raw[2..];
        return int.TryParse(raw.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : -1;
    }

    private static void SetETag(HttpContext http, int version) => http.Response.Headers.ETag = $"\"{version}\"";

    private static JsonElement? Json(string? text)
    {
        if (text is null) return null;
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static object ToDto(SettingView s) => new
    {
        key = s.Key,
        module = s.Module,
        kind = s.Kind,
        value = Json(s.ValueJson),
        defaultValue = Json(s.DefaultValueJson),
        source = s.Source,
        configuredValue = Json(s.ConfiguredValueJson),
        envDiffers = s.EnvDiffers,
        invalid = s.Invalid,
        updatedAt = s.UpdatedAt,
        updatedBy = s.UpdatedBy is { } author ? new { id = author.Id, userName = author.UserName } : null,
        version = s.Version,
        schema = new
        {
            min = Json(s.Schema.MinJson),
            max = Json(s.Schema.MaxJson),
            nullable = s.Schema.Nullable,
            unit = s.Schema.Unit,
            fields = s.Schema.Fields?.Select(f => new
            {
                name = f.Name,
                kind = f.Kind,
                min = Json(f.MinJson),
                max = Json(f.MaxJson),
                nullable = f.Nullable,
                unit = f.Unit,
            }).ToList(),
        },
    };

    private static IResult Problem(string code, IReadOnlyList<SettingRuleFailure>? errors = null, string? currentJson = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (code == SettingsErrorCodes.InvalidValue)
            extensions["errors"] = errors?.Select(e => new { rule = e.Rule, message = e.Message }).ToList();
        if (currentJson is not null)
            extensions["current"] = Json(currentJson);
        return Results.Problem(statusCode: StatusOf(code), title: "The settings request was refused", extensions: extensions);
    }

    private static int StatusOf(string code) => code switch
    {
        SettingsErrorCodes.InvalidValue => StatusCodes.Status400BadRequest,
        SettingsErrorCodes.SuperadminRequired or SettingsErrorCodes.SessionKindNotAllowed or SettingsErrorCodes.InteractiveSessionRequired =>
            StatusCodes.Status403Forbidden,
        SettingsErrorCodes.NotFound => StatusCodes.Status404NotFound,
        SettingsErrorCodes.VersionMismatch => StatusCodes.Status412PreconditionFailed,
        SettingsErrorCodes.VersionRequired => StatusCodes.Status428PreconditionRequired,
        _ => StatusCodes.Status500InternalServerError,
    };
}

using DeviceCloud.Identity.Contracts;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application;

public sealed record SettingSchemaView(string? MinJson, string? MaxJson, bool Nullable, string? Unit, IReadOnlyList<SettingFieldView>? Fields);

public sealed record SettingFieldView(string Name, string Kind, string? MinJson, string? MaxJson, bool Nullable, string? Unit);

public sealed record SettingAuthor(Guid Id, string UserName);

/// <summary>A setting as the superadmin sees it (settings.md 9). <paramref name="ValueJson"/> is the value in force.</summary>
public sealed record SettingView(
    string Key, string Module, string Kind, string ValueJson, string DefaultValueJson, string Source, string? ConfiguredValueJson,
    bool EnvDiffers, bool Invalid, DateTimeOffset UpdatedAt, SettingAuthor? UpdatedBy, int Version, SettingSchemaView Schema);

/// <summary>Lists the business settings of the catalog (settings.md 6).</summary>
public sealed class ListSettings(
    SettingCatalog catalog, ISettingRepository repository, ISettingsConfigurationSource configuration, IIdentityQueries identities,
    SettingsAccess access)
{
    public async Task<SettingResult<IReadOnlyList<SettingView>>> ExecuteAsync(
        CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        if (await access.CheckAsync(principal, "settings.list", sourceAddress, ct) is { } denied)
            return SettingResult<IReadOnlyList<SettingView>>.Fail(denied);

        var records = (await repository.ListAsync(ct)).ToDictionary(r => r.Key, StringComparer.Ordinal);
        var evaluated = SettingsEvaluation.Evaluate(catalog, records);
        var authors = new Dictionary<Guid, SettingAuthor?>();
        var views = new List<SettingView>(catalog.Entries.Count);
        foreach (var entry in catalog.Entries)
        {
            // A catalog entry without a row only happens before the seeding: there is nothing to show.
            if (!records.TryGetValue(entry.Key, out var record))
                continue;

            var configured = Configured(entry);
            var value = evaluated.Values[entry.Key];
            views.Add(new SettingView(
                entry.Key, entry.Definition.Module, entry.Definition.Kind.ToString(), value, entry.DefaultJson, record.Source.ToString(),
                configured, configured is not null && configured != value, evaluated.Invalid.ContainsKey(entry.Key), record.UpdatedAt,
                await AuthorAsync(record.UpdatedByUserId, authors, ct), record.Version, Schema(entry.Definition)));
        }

        return SettingResult<IReadOnlyList<SettingView>>.Ok(views);
    }

    // Canonical when valid, so that it compares with the value in force; as configured otherwise.
    private string? Configured(CatalogEntry entry)
    {
        if (configuration.GetConfiguredJson(entry.Definition) is not { } json)
            return null;
        return SettingValue.Validate(entry.Schema, json).Count == 0 ? SettingValue.Canonicalize(entry.Schema, json) : json;
    }

    private async Task<SettingAuthor?> AuthorAsync(Guid? userId, Dictionary<Guid, SettingAuthor?> cache, CancellationToken ct)
    {
        if (userId is not { } id)
            return null;
        if (!cache.TryGetValue(id, out var author))
        {
            var user = await identities.GetUserSummaryAsync(id, ct);
            cache[id] = author = user is null ? null : new SettingAuthor(user.Id, user.UserName);
        }

        return author;
    }

    private static SettingSchemaView Schema(SettingDefinition d) => new(
        d.MinValueJson, d.MaxValueJson, d.Nullable, Unit(d.Kind),
        d.Kind != SettingKind.Composite
            ? null
            : [.. (d.Fields ?? []).Select(f => new SettingFieldView(f.Name, f.Kind.ToString(), f.MinValueJson, f.MaxValueJson, f.Nullable, Unit(f.Kind)))]);

    private static string? Unit(SettingKind kind) => kind switch
    {
        SettingKind.Bytes => "bytes",
        SettingKind.Percent => "percent",
        SettingKind.Duration => "iso8601",
        _ => null,
    };
}

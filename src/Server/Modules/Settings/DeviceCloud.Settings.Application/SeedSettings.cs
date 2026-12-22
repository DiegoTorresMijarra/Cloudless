using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application;

/// <summary>The configuration cannot be used to start the Host (settings.md 7.1).</summary>
public sealed class SettingsStartupException(string message) : Exception(message);

public enum SeedNoticeKind
{
    /// <summary>The configured value is not valid and the setting is edited, so the database wins (warning).</summary>
    InvalidConfiguredValue,

    /// <summary>The setting is edited and the configuration says something else (warning).</summary>
    ConfiguredValueDiffers,

    /// <summary>The stored value is not valid or breaks a rule: the default is used (error).</summary>
    InvalidStoredValue,
}

public sealed record SeedNotice(SeedNoticeKind Kind, string Key, string Reason, string? StoredJson, string? ConfiguredJson);

/// <summary>What the seeding did; the host writes the notices to the log.</summary>
public sealed record SeedReport(IReadOnlyList<string> Created, IReadOnlyList<string> Updated, IReadOnlyList<SeedNotice> Notices);

/// <summary>Creates and updates the settings from the configuration when the Host starts, and loads the snapshot (settings.md 7.1). System use case.</summary>
public sealed class SeedSettings(
    SettingCatalog catalog,
    ISettingRepository repository,
    ISettingsEditLock editLock,
    ISettingsConfigurationSource configuration,
    ISettingsUnitOfWork unitOfWork,
    ISettingsSnapshotStore snapshot,
    TimeProvider clock)
{
    private sealed record Plan(List<SettingRecord> Inserts, List<SettingRecord> Updates, List<SeedNotice> Notices, Dictionary<string, SettingRecord> Rows);

    public async Task<SeedReport> RunAsync(CancellationToken ct)
    {
        var plan = await unitOfWork.ExecuteAsync(SeedAsync, ct);
        await snapshot.ApplyAsync([.. plan.Rows.Values], ct);

        var notices = plan.Notices;
        foreach (var (key, reason) in SettingsEvaluation.Evaluate(catalog, plan.Rows).Invalid)
            notices.Add(new(SeedNoticeKind.InvalidStoredValue, key, reason, plan.Rows[key].ValueJson, null));
        return new([.. plan.Inserts.Select(r => r.Key)], [.. plan.Updates.Select(r => r.Key)], notices);
    }

    private async Task<Plan> SeedAsync(CancellationToken ct)
    {
        await using var held = await editLock.AcquireAsync(ct);
        var stored = (await repository.ListAsync(ct)).ToDictionary(r => r.Key, StringComparer.Ordinal);
        var plan = new Plan([], [], [], new(stored, StringComparer.Ordinal));
        foreach (var entry in catalog.Entries)
            PlanEntry(entry, stored.GetValueOrDefault(entry.Key), plan);

        // Nothing is written if a rule is broken and nobody edited any of its settings: the configuration is wrong.
        foreach (var violation in SettingsEvaluation.Check(catalog, SettingsEvaluation.Resolve(catalog, plan.Rows)))
        {
            if (!violation.Keys.Any(k => plan.Rows.TryGetValue(k, out var row) && row.Source == SettingSource.Edited))
                throw new SettingsStartupException(
                    $"The settings {string.Join(", ", violation.Keys)} break the rule {violation.Rule}: {violation.Message}");
        }

        foreach (var row in plan.Inserts)
            await repository.InsertIfMissingAsync(row, ct);
        foreach (var row in plan.Updates)
            await repository.UpdateIfVersionAsync(row, row.Version - 1, ct);
        return plan;
    }

    private void PlanEntry(CatalogEntry entry, SettingRecord? row, Plan plan)
    {
        var configured = configuration.GetConfiguredJson(entry.Definition);
        string? canonical = null;
        if (configured is not null)
        {
            if (SettingValue.Validate(entry.Schema, configured) is [var error, ..])
            {
                var reason = Describe(entry, error);
                if (row?.Source != SettingSource.Edited)
                    throw new SettingsStartupException($"Setting {entry.Key}: the configured value {configured} is not valid ({reason}).");
                plan.Notices.Add(new(SeedNoticeKind.InvalidConfiguredValue, entry.Key, reason, row.ValueJson, configured));
            }
            else
            {
                canonical = SettingValue.Canonicalize(entry.Schema, configured);
            }
        }

        var now = clock.GetUtcNow();
        if (row is null)
        {
            var created = new SettingRecord(
                entry.Key, canonical ?? entry.DefaultJson, canonical is null ? SettingSource.Default : SettingSource.Environment, canonical, now, null, 1);
            plan.Inserts.Add(created);
            plan.Rows[entry.Key] = created;
            return;
        }

        if (canonical is null || canonical == Canonical(entry, row.ValueJson))
            return;
        if (row.Source == SettingSource.Edited)
        {
            plan.Notices.Add(new(
                SeedNoticeKind.ConfiguredValueDiffers, entry.Key, "the setting was edited, the database wins", row.ValueJson, canonical));
            return;
        }

        var updated = row with
        {
            ValueJson = canonical,
            Source = SettingSource.Environment,
            SeededValueJson = canonical,
            UpdatedAt = now,
            UpdatedByUserId = null,
            Version = row.Version + 1,
        };
        plan.Updates.Add(updated);
        plan.Rows[entry.Key] = updated;
    }

    private static string Canonical(CatalogEntry entry, string json) =>
        SettingValue.Validate(entry.Schema, json).Count == 0 ? SettingValue.Canonicalize(entry.Schema, json) : json;

    private static string Describe(CatalogEntry entry, SettingValueError error)
    {
        var schema = error.Field is { } field ? entry.Schema.Fields!.Single(f => f.Name == field).Schema : entry.Schema;
        var where = error.Field is null ? "" : $"field {error.Field}, ";
        return error.Rule == "range" ? $"{where}allowed range {SettingValue.DescribeRange(schema)}" : $"{where}{error.Rule}: {error.Message}";
    }
}

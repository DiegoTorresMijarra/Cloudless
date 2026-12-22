using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application;

/// <summary>A setting after an edit or a reset.</summary>
public sealed record SettingChange(int Version, string ValueJson, string Source);

/// <summary>Changes the value of a setting (settings.md 7.2).</summary>
public sealed class UpdateSetting(SettingsAccess access, SettingEditor editor)
{
    public async Task<SettingResult<SettingChange>> ExecuteAsync(
        CurrentPrincipal principal, string key, string? valueJson, int? ifMatch, string? sourceAddress, CancellationToken ct)
    {
        if (await access.CheckAsync(principal, "settings.update", sourceAddress, ct) is { } denied)
            return SettingResult<SettingChange>.Fail(denied);

        return await editor.ApplyAsync(principal, key, ifMatch, SettingsAuditActions.Changed, sourceAddress,
            (entry, record) =>
            {
                var errors = SettingValue.Validate(entry.Schema, valueJson);
                if (errors.Count > 0)
                    return new(null, errors);
                return new(record with
                {
                    ValueJson = SettingValue.Canonicalize(entry.Schema, valueJson!),
                    Source = SettingSource.Edited,
                    UpdatedByUserId = principal.UserId,
                }, []);
            }, ct);
    }
}

/// <summary>Returns a setting to the configured value or, if there is none, to the default (settings.md 7.2).</summary>
public sealed class ResetSetting(SettingsAccess access, SettingEditor editor, ISettingsConfigurationSource configuration)
{
    public async Task<SettingResult<SettingChange>> ExecuteAsync(
        CurrentPrincipal principal, string key, int? ifMatch, string? sourceAddress, CancellationToken ct)
    {
        if (await access.CheckAsync(principal, "settings.reset", sourceAddress, ct) is { } denied)
            return SettingResult<SettingChange>.Fail(denied);

        return await editor.ApplyAsync(principal, key, ifMatch, SettingsAuditActions.Reset, sourceAddress,
            (entry, record) =>
            {
                if (configuration.GetConfiguredJson(entry.Definition) is not { } configured)
                    return new(record with
                    {
                        ValueJson = entry.DefaultJson,
                        Source = SettingSource.Default,
                        SeededValueJson = null,
                        UpdatedByUserId = null,
                    }, []);

                var errors = SettingValue.Validate(entry.Schema, configured);
                if (errors.Count > 0)
                    return new(null, errors);
                var value = SettingValue.Canonicalize(entry.Schema, configured);
                return new(record with
                {
                    ValueJson = value,
                    Source = SettingSource.Environment,
                    SeededValueJson = value,
                    UpdatedByUserId = null,
                }, []);
            }, ct);
    }
}

/// <summary>The row to store, or why the new value is not acceptable on its own.</summary>
public sealed record SettingProposal(SettingRecord? Record, IReadOnlyList<SettingValueError> Errors);

/// <summary>
/// The steps shared by an edit and a reset: catalog, version, value, then under the edit lock the version check, the rules over the
/// proposed snapshot and the write; after the commit the reload, the event and the audit (settings.md 7.2).
/// </summary>
public sealed class SettingEditor(
    SettingCatalog catalog, ISettingRepository repository, ISettingsEditLock editLock, ISettingsUnitOfWork unitOfWork,
    ISettingsSnapshotStore snapshot, ISettingsEventPublisher publisher, IAuditLog audit, TimeProvider clock)
{
    public async Task<SettingResult<SettingChange>> ApplyAsync(
        CurrentPrincipal principal, string key, int? ifMatch, string auditAction, string? sourceAddress,
        Func<CatalogEntry, SettingRecord, SettingProposal> propose, CancellationToken ct)
    {
        if (catalog.Find(key) is not { } entry)
            return SettingResult<SettingChange>.Fail(SettingsErrorCodes.NotFound);
        if (ifMatch is not { } expected)
            return SettingResult<SettingChange>.Fail(SettingsErrorCodes.VersionRequired);

        // Type and range do not depend on the stored row: they are checked before taking the lock.
        var draft = propose(entry, new SettingRecord(entry.Key, entry.DefaultJson, SettingSource.Default, null, default, null, expected));
        if (draft.Record is null)
            return SettingResult<SettingChange>.Invalid([.. draft.Errors.Select(e => new SettingRuleFailure(e.Rule, e.Message))]);

        var outcome = await unitOfWork.ExecuteAsync(token => WriteAsync(entry, expected, propose, token), ct);
        if (outcome.Failure is { } failure)
            return failure;

        // Committed: the reload, the event and the audit are no longer cancelled by the caller.
        var (before, after) = (outcome.Before!, outcome.After!);
        await snapshot.ApplyAsync(await repository.ListAsync(CancellationToken.None), CancellationToken.None);
        await publisher.PublishAsync(new SettingChanged(entry.Key, snapshot.Current.Revision, principal.UserId), CancellationToken.None);
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(principal.UserId), auditAction, AuditOutcome.Succeeded,
            null, null, new Dictionary<string, string>
            {
                ["key"] = entry.Key,
                ["oldValue"] = outcome.OldValue!,
                ["newValue"] = after.ValueJson,
                ["oldSource"] = before.Source.ToString(),
            }, sourceAddress), CancellationToken.None);

        return SettingResult<SettingChange>.Ok(new(after.Version, after.ValueJson, after.Source.ToString()));
    }

    private async Task<Outcome> WriteAsync(
        CatalogEntry entry, int expected, Func<CatalogEntry, SettingRecord, SettingProposal> propose, CancellationToken ct)
    {
        await using var held = await editLock.AcquireAsync(ct);
        var records = (await repository.ListAsync(ct)).ToDictionary(r => r.Key, StringComparer.Ordinal);
        if (!records.TryGetValue(entry.Key, out var before))
            return new(SettingResult<SettingChange>.Fail(SettingsErrorCodes.NotFound));

        var inForce = SettingsEvaluation.Evaluate(catalog, records).Values[entry.Key];
        if (before.Version != expected)
            return new(SettingResult<SettingChange>.Stale(inForce));

        var proposal = propose(entry, before);
        if (proposal.Record is null)
            return new(SettingResult<SettingChange>.Invalid([.. proposal.Errors.Select(e => new SettingRuleFailure(e.Rule, e.Message))]));
        var after = proposal.Record with { UpdatedAt = clock.GetUtcNow(), Version = expected + 1 };

        // Only the rules that involve this setting: another broken rule does not block the edit.
        records[entry.Key] = after;
        var broken = SettingsEvaluation.Check(catalog, SettingsEvaluation.Resolve(catalog, records))
            .Where(v => v.Keys.Contains(entry.Key, StringComparer.Ordinal))
            .Select(v => new SettingRuleFailure(v.Rule, v.Message))
            .ToList();
        if (broken.Count > 0)
            return new(SettingResult<SettingChange>.Invalid(broken));

        return await repository.UpdateIfVersionAsync(after, expected, ct)
            ? new(null, before, after, inForce)
            : new(SettingResult<SettingChange>.Stale(inForce));
    }

    private sealed record Outcome(
        SettingResult<SettingChange>? Failure, SettingRecord? Before = null, SettingRecord? After = null, string? OldValue = null);
}

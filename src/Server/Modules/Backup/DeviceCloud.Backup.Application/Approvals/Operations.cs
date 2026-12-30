using DeviceCloud.Storage.Contracts;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Approvals;

internal sealed record CreateJobParams(Guid? DeviceId, string? Name, Guid? TargetFolderId, IReadOnlyList<SourceInput>? Sources, ScheduleInput? Schedule,
    FiltersInput? Filters = null, string? DeleteMode = null, bool? Enabled = null);

/// <summary>Partial: an omitted field keeps the current value; <c>sources</c> replaces the whole list.</summary>
internal sealed record UpdateJobParams(Guid? JobId, int? Revision = null, string? Name = null, Guid? TargetFolderId = null,
    IReadOnlyList<SourceInput>? Sources = null, ScheduleInput? Schedule = null, FiltersInput? Filters = null, string? DeleteMode = null, bool? Enabled = null);

internal sealed record DeleteJobParams(Guid? JobId);

internal sealed record CancelRunParams(Guid? RunId);

/// <summary>What the approvable Job operations share (backup.md 17.2, approvals.md 3.2).</summary>
internal static class JobApprovals
{
    private const string AiReads = "La IA que lo pide podrá leer lo que copie este Job";
    private const string Sensitive = "Este origen suele contener credenciales o datos privados";
    private const string GoneText = "El elemento ya no existe o no tienes acceso a él.";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>The closed list of backup.md 17.2, as segment sequences.</summary>
    private static readonly string[] SensitiveFolders =
    [
        ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".config/gcloud", ".password-store", "appdata/roaming/microsoft/credentials",
        "appdata/local/microsoft/credentials", "appdata/roaming/microsoft/protect", "appdata/local/google/chrome/user data",
        "appdata/roaming/mozilla/firefox/profiles", ".mozilla", ".config/google-chrome", ".config/chromium",
    ];

    public static T? Parse<T>(JsonElement parameters) where T : class
    {
        try
        {
            return parameters.ValueKind == JsonValueKind.Object ? parameters.Deserialize<T>(Strict) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsComplete(IReadOnlyList<SourceInput>? sources) =>
        sources is not null && sources.All(s => s is { Name: not null, ClientPath: not null });

    public static bool IsComplete(ScheduleInput? schedule) => schedule is { Kind: not null, TimeZone: not null };

    public static async Task<bool> CanReadAsync(JobSupport support, CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        await support.AuthorizeAsync(principal, NodeActions.Read, nodeId, ct) is not AuthorizationDecision.Denied;

    public static bool IsSensitive(string clientPath)
    {
        var path = clientPath.Replace('\\', '/').ToLowerInvariant();
        var trimmed = path.TrimEnd('/');
        // The drive root and "/".
        if (trimmed.Length == 0 || (trimmed.Length == 2 && trimmed[1] == ':')) return true;
        if (trimmed == "/etc" || trimmed.StartsWith("/etc/", StringComparison.Ordinal)) return true;
        var wrapped = "/" + trimmed.Trim('/') + "/";
        if (SensitiveFolders.Any(f => wrapped.Contains("/" + f + "/", StringComparison.Ordinal))) return true;
        var file = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        return file.EndsWith(".kdbx", StringComparison.Ordinal) || file.EndsWith(".pem", StringComparison.Ordinal) || file.EndsWith(".key", StringComparison.Ordinal)
            || file.StartsWith("id_rsa", StringComparison.Ordinal) || file.StartsWith("id_ed25519", StringComparison.Ordinal);
    }

    /// <summary>
    /// The approver's description has no requester principal, so the current scope of the AI cannot be computed: it always warns.
    /// </summary>
    public static List<string> Warnings(IEnumerable<string> clientPaths) =>
        [AiReads, .. clientPaths.Where(IsSensitive).Distinct().Select(p => $"{Sensitive}: {Quoted(p)}")];

    /// <summary>For the summary, which the AI can read: only over the paths it wrote itself.</summary>
    public static string SummaryWarnings(IEnumerable<SourceInput> written) => string.Concat(Warnings(written.Select(s => s.ClientPath)).Select(w => ". " + w));

    /// <summary>A path or a pattern, whole and between quotes: it cannot pass for a sentence of the server.</summary>
    public static string Quoted(string text) => DisplayText.Quote(text, int.MaxValue);

    public static string ScheduleText(ScheduleInput s) => DisplayText.Clean(
        (s.Kind == "cron" ? $"cron {s.Cron}" : $"cada {s.IntervalMinutes} minutos") + $" ({s.TimeZone})"
        + (s.WifiOnly ? ", solo con wifi" : "") + (s.ChargingOnly ? ", solo cargando" : ""), int.MaxValue);

    public static string FiltersText(FiltersInput? f) => IsEmpty(f)
        ? "sin filtros"
        : $"incluir [{string.Join(", ", (f!.Include ?? []).Select(Quoted))}], excluir [{string.Join(", ", (f.Exclude ?? []).Select(Quoted))}], "
            + $"tamaño máximo {f.MaxFileSizeBytes?.ToString() ?? "sin límite"}" + (f.ExcludeHidden ? ", sin ocultos" : "");

    private static bool IsEmpty(FiltersInput? f) =>
        f is null || (f.Include is null or { Count: 0 } && f.Exclude is null or { Count: 0 } && f.MaxFileSizeBytes is null && !f.ExcludeHidden);

    /// <summary>Whether a file the filters leave out today could be copied with the new ones.</summary>
    private static bool Widens(FiltersInput? before, FiltersInput? after)
    {
        var (include, newInclude) = (before?.Include ?? [], after?.Include ?? []);
        return (before?.Exclude ?? []).Except(after?.Exclude ?? []).Any()
            || (include.Count > 0 && (newInclude.Count == 0 || newInclude.Except(include).Any()))
            || (before?.MaxFileSizeBytes is { } max && !(after?.MaxFileSizeBytes <= max))
            || (before?.ExcludeHidden == true && after?.ExcludeHidden != true);
    }

    /// <summary>What a change of sources or filters takes away; a source is told apart by its path.</summary>
    public static IEnumerable<string> Losses(JobDefinition before, JobDefinition after)
    {
        foreach (var source in before.Sources)
        {
            var path = Quoted(source.ClientPath);
            var kept = after.Sources.Where(s => s.ClientPath == source.ClientPath).ToList();
            if (kept.Count == 0)
            {
                yield return $"El origen {DisplayText.Quote(source.Name)} ({path}) deja de copiarse";
                continue;
            }
            if (kept.All(s => s.Name != source.Name))
                yield return $"El origen {DisplayText.Quote(source.Name)} ({path}) cambia de nombre al indicado por la IA";
            // The filters of a source replace those of the Job (backup.md 7.1).
            if (kept.Any(s => Widens(source.Filters ?? before.Filters, s.Filters ?? after.Filters)))
                yield return $"En {path} se empezará a copiar lo que hoy se excluye";
        }
    }

    public static string DeleteModeText(string mode) => mode == "propagate" ? "se propagan (propagate)" : "se conservan (keep)";

    public static object Detail(string label, string value) => new { label, value };

    public static object Destination(string name, string path) => new { role = "destination", kind = "folder", name, path };

    public static async Task<object> DestinationAsync(JobSupport support, CurrentPrincipal approver, Guid nodeId, CancellationToken ct)
    {
        var path = await support.TrimmedPathOfAsync(approver, nodeId, ct);
        return Destination(path[(path.LastIndexOf('/') + 1)..], path);
    }

    /// <summary><paramref name="fingerprint"/> is what Approvals stores and compares again before executing.</summary>
    public static ApprovalPreparation Ok(IReadOnlyList<Guid> nodes, JsonElement fingerprint, string summary, AiText? aiText = null) =>
        new ApprovalPreparation.Ok(nodes, fingerprint, summary, aiText);

    /// <summary>The names the AI wrote: of the Job and of each source.</summary>
    public static AiText? Names(string? jobName, IReadOnlyList<SourceInput>? sources) =>
        AiText.Of([("Nombre del Job", jobName), .. (sources ?? []).Select(s => ("Nombre del origen", (string?)s.Name))]);

    public static ApprovalPreparation Rejected(string code) => new ApprovalPreparation.Rejected(code);

    /// <summary>A definition that does not build: of a refused path only the reason is told (issue 0148), never the path or a stored name.</summary>
    public static ApprovalPreparation Rejected(JobOutcome<JobView> failure) => new ApprovalPreparation.Rejected(failure.Code!)
    {
        Details = failure.ClientPath is { } issue ? new Dictionary<string, string> { ["reason"] = issue.Reason } : null,
    };

    public static ApprovalExecution Failed(string code) => new ApprovalExecution.Failed(code);

    public static ApprovalExecution Succeeded(object result) => new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(result));

    public static ApprovalView View(IReadOnlyList<object> targets, IReadOnlyList<object> details, IReadOnlyList<string> warnings)
    {
        var content = JsonSerializer.SerializeToElement(new { targets, details, warnings });
        return new ApprovalView(content, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content))));
    }

    public static ApprovalView Gone() => View([], [], [GoneText]);

    public static JsonElement Print(object value) => JsonSerializer.SerializeToElement(new[] { value });
}

public sealed class CreateJobApproval(JobSupport support, CreateJob create) : IApprovalOperation
{
    private const string Name = "backup.create_job";

    public string Operation => Name;
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;
    public bool RequiresReauthentication => true;

    private static CreateJobParams? Parse(JsonElement parameters) =>
        JobApprovals.Parse<CreateJobParams>(parameters) is { DeviceId: not null, Name: not null, TargetFolderId: not null } p
        && JobApprovals.IsComplete(p.Sources) && JobApprovals.IsComplete(p.Schedule)
            ? p
            : null;

    private static JobDefinition Definition(CreateJobParams p) =>
        new(p.Name!, p.TargetFolderId!.Value, p.Sources!, p.Schedule!, p.Filters, p.DeleteMode ?? "keep", p.Enabled);

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal principal, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } p) return JobApprovals.Rejected(JobErrorCodes.InvalidRequest);
        var (device, code) = await support.LoadOwnDeviceAsync(principal, p.DeviceId!.Value, requireActive: true, Name, null, ct);
        if (device is null) return JobApprovals.Rejected(code!);
        var (_, failure) = support.Build(Definition(p), device.Platform);
        if (failure is not null) return JobApprovals.Rejected(failure);
        var target = p.TargetFolderId!.Value;
        if (!await JobApprovals.CanReadAsync(support, principal, target, ct)) return JobApprovals.Rejected(JobErrorCodes.NodeNotFound);
        // The paths were written by the AI, so it may read them back; the names only travel as its own text.
        var summary = $"Crear un Job de backup en el Dispositivo {DisplayText.Quote(device.Name)} que copie "
            + string.Join(", ", p.Sources!.Select(s => JobApprovals.Quoted(s.ClientPath))) + $"; pauta: {JobApprovals.ScheduleText(p.Schedule!)}"
            + JobApprovals.SummaryWarnings(p.Sources!);
        return JobApprovals.Ok([target], await FingerprintAsync(parameters, ct), summary,
            JobApprovals.Names(p.Name, p.Sources));
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } p) return JobApprovals.Gone();
        var (device, _) = await support.LoadOwnDeviceAsync(approver, p.DeviceId!.Value, requireActive: true, Name, null, ct);
        var target = p.TargetFolderId!.Value;
        if (device is null || !await JobApprovals.CanReadAsync(support, approver, target, ct)) return JobApprovals.Gone();
        List<object> details =
        [
            JobApprovals.Detail("Dispositivo", DisplayText.Clean(device.Name)),
            JobApprovals.Detail("Pauta", JobApprovals.ScheduleText(p.Schedule!)),
            .. p.Sources!.Select(s => JobApprovals.Detail("Origen", JobApprovals.Quoted(s.ClientPath))),
            JobApprovals.Detail("Filtros", JobApprovals.FiltersText(p.Filters)),
            .. p.Sources!.Where(s => s.Filters is not null)
                .Select(s => JobApprovals.Detail($"Filtros de {JobApprovals.Quoted(s.ClientPath)}", JobApprovals.FiltersText(s.Filters))),
            JobApprovals.Detail("Borrados", JobApprovals.DeleteModeText(p.DeleteMode ?? "keep")),
            JobApprovals.Detail("Activado", p.Enabled == false ? "no" : "sí"),
        ];
        return JobApprovals.View([await JobApprovals.DestinationAsync(support, approver, target, ct)], details,
            JobApprovals.Warnings(p.Sources!.Select(s => s.ClientPath)));
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } p) return JobApprovals.Print(new { missing = true });
        var target = p.TargetFolderId!.Value;
        return JobApprovals.Print(new
        {
            deviceId = p.DeviceId,
            targetNodeId = target,
            targetState = (await support.NodeStateAsync(target, ct))?.ToString(),
            targetPath = await support.PathOfAsync(target, ct),
        });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } p) return JobApprovals.Failed(JobErrorCodes.InvalidRequest);
        try
        {
            var outcome = await create.ExecuteAsync(approver, new CreateJobCommand(p.DeviceId!.Value, Definition(p)), null, ct);
            return outcome.IsOk ? JobApprovals.Succeeded(new { jobId = outcome.Value!.Id, revision = outcome.Value.Revision }) : JobApprovals.Failed(outcome.Code!);
        }
        catch (BackupDomainException e)
        {
            return JobApprovals.Failed(e.Code);
        }
    }
}

public sealed class UpdateJobApproval(JobSupport support, IBackupJobRepository jobs, UpdateJob update) : IApprovalOperation
{
    private const string Name = "backup.update_job";

    public string Operation => Name;
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;
    public bool RequiresReauthentication => true;

    private static UpdateJobParams? Parse(JsonElement parameters) =>
        JobApprovals.Parse<UpdateJobParams>(parameters) is { JobId: not null } p
        && (p.Sources is null || JobApprovals.IsComplete(p.Sources)) && (p.Schedule is null || JobApprovals.IsComplete(p.Schedule))
            ? p
            : null;

    private static JobDefinition Merge(BackupJob job, UpdateJobParams p)
    {
        var current = JobView.Of(job, "", false, null);
        return new(p.Name ?? current.Name, p.TargetFolderId ?? current.TargetFolderId, p.Sources ?? current.Sources, p.Schedule ?? current.Schedule,
            p.Filters ?? current.Filters, p.DeleteMode ?? current.DeleteMode, p.Enabled ?? current.Enabled);
    }

    private async Task<(BackupJob? Job, string? Code)> FindAsync(CurrentPrincipal principal, Guid jobId, CancellationToken ct)
    {
        var (job, code) = await support.FindOwnJobAsync(principal, jobs, jobId, Name, null, ct);
        if (job is null) return (null, code);
        return await JobApprovals.CanReadAsync(support, principal, job.DeviceRootNodeId.Value, ct) ? (job, null) : (null, JobErrorCodes.JobNotFound);
    }

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal principal, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } p) return JobApprovals.Rejected(JobErrorCodes.InvalidRequest);
        if (p.Revision is null) return JobApprovals.Rejected(JobErrorCodes.RevisionRequired);
        var (job, code) = await FindAsync(principal, p.JobId!.Value, ct);
        if (job is null) return JobApprovals.Rejected(code!);
        var (device, deviceCode) = await support.LoadOwnDeviceAsync(principal, job.DeviceId.Value, requireActive: true, Name, null, ct);
        if (device is null) return JobApprovals.Rejected(deviceCode!);
        // A Job that changes after this is told apart by the fingerprint.
        if (p.Revision != job.Revision) return new ApprovalPreparation.Rejected(JobErrorCodes.RevisionMismatch) { TargetChanged = true };
        var merged = Merge(job, p);
        var (_, failure) = support.Build(merged, device.Platform);
        if (failure is not null) return JobApprovals.Rejected(failure);
        List<Guid> nodes = [job.DeviceRootNodeId.Value];
        if (p.TargetFolderId is { } target && target != job.TargetFolderNodeId.Value)
        {
            if (!await JobApprovals.CanReadAsync(support, principal, target, ct)) return JobApprovals.Rejected(JobErrorCodes.NodeNotFound);
            nodes.Add(target);
        }
        var summary = $"Cambiar el Job {DisplayText.Quote(job.Name)} del Dispositivo {DisplayText.Quote(device.Name)}"
            + (p.Sources is null ? "" : "; orígenes nuevos: " + string.Join(", ", p.Sources.Select(s => JobApprovals.Quoted(s.ClientPath))))
            + (p.Schedule is null ? "" : $"; pauta nueva: {JobApprovals.ScheduleText(p.Schedule)}")
            + (p.Enabled is null ? "" : p.Enabled.Value ? "; activarlo" : "; desactivarlo")
            + JobApprovals.SummaryWarnings(p.Sources ?? []);
        return JobApprovals.Ok(nodes, await FingerprintAsync(parameters, ct), summary,
            JobApprovals.Names(p.Name, p.Sources));
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } p) return JobApprovals.Gone();
        var (job, _) = await FindAsync(approver, p.JobId!.Value, ct);
        if (job is null) return JobApprovals.Gone();
        var (device, _) = await support.LoadOwnDeviceAsync(approver, job.DeviceId.Value, requireActive: false, Name, null, ct);
        if (device is null || (p.TargetFolderId is { } target && !await JobApprovals.CanReadAsync(support, approver, target, ct))) return JobApprovals.Gone();
        var before = Merge(job, new UpdateJobParams(p.JobId));
        var after = Merge(job, p);
        List<object> details = [JobApprovals.Detail("Job", DisplayText.Clean(job.Name)), JobApprovals.Detail("Dispositivo", DisplayText.Clean(device.Name))];

        void Change(string label, string old, string @new)
        {
            if (old != @new) details.Add(JobApprovals.Detail(label, $"{old} → {@new}"));
        }

        if (p.Name is not null && p.Name != job.Name) details.Add(JobApprovals.Detail("Nombre", "cambia al nombre indicado por la IA"));
        // By identifier: two folders the approver cannot read are written the same way.
        if (before.TargetFolderId != after.TargetFolderId)
        {
            var from = await support.TrimmedPathOfAsync(approver, before.TargetFolderId, ct);
            var to = await support.TrimmedPathOfAsync(approver, after.TargetFolderId, ct);
            details.Add(JobApprovals.Detail("Destino", $"{from} → {to}"));
        }
        Change("Pauta", JobApprovals.ScheduleText(before.Schedule), JobApprovals.ScheduleText(after.Schedule));
        Change("Filtros", JobApprovals.FiltersText(before.Filters), JobApprovals.FiltersText(after.Filters));
        Change("Borrados", JobApprovals.DeleteModeText(before.DeleteMode), JobApprovals.DeleteModeText(after.DeleteMode));
        Change("Activado", before.Enabled == true ? "sí" : "no", after.Enabled == true ? "sí" : "no");

        foreach (var (when, definition) in new (string, JobDefinition)[] { ("antes", before), ("después", after) })
        {
            foreach (var source in definition.Sources)
            {
                var path = JobApprovals.Quoted(source.ClientPath);
                details.Add(JobApprovals.Detail($"Origen ({when})", path));
                details.Add(JobApprovals.Detail($"Filtros {when} de {path}",
                    JobApprovals.FiltersText(source.Filters ?? definition.Filters)));
            }
        }
        return JobApprovals.View([await JobApprovals.DestinationAsync(support, approver, after.TargetFolderId, ct)], details,
            [.. JobApprovals.Warnings(before.Sources.Concat(after.Sources).Select(s => s.ClientPath)), .. JobApprovals.Losses(before, after)]);
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        var p = Parse(parameters);
        var job = p is null ? null : await jobs.GetAsync(new BackupJobId(p.JobId!.Value), ct);
        return job is null || job.IsDeleted
            ? JobApprovals.Print(new { jobId = p?.JobId, missing = true })
            : JobApprovals.Print(new { jobId = job.Id.Value, revision = job.Revision, targetNodeId = job.TargetFolderNodeId.Value, enabled = job.Enabled });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { Revision: not null } p) return JobApprovals.Failed(JobErrorCodes.InvalidRequest);
        var (job, code) = await support.FindOwnJobAsync(approver, jobs, p.JobId!.Value, Name, null, ct);
        if (job is null) return JobApprovals.Failed(code!);
        try
        {
            var outcome = await update.ExecuteAsync(approver, p.JobId.Value, p.Revision, Merge(job, p), null, ct);
            return outcome.IsOk
                ? JobApprovals.Succeeded(new { jobId = outcome.Value!.Id, revision = outcome.Value.Revision, enabled = outcome.Value.Enabled })
                : JobApprovals.Failed(outcome.Code!);
        }
        catch (BackupDomainException e)
        {
            return JobApprovals.Failed(e.Code);
        }
    }
}

public sealed class DeleteJobApproval(JobSupport support, IBackupJobRepository jobs, ManageJob manage) : IApprovalOperation
{
    private const string Name = "backup.delete_job";

    public string Operation => Name;
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    private static Guid? Parse(JsonElement parameters) => JobApprovals.Parse<DeleteJobParams>(parameters)?.JobId;

    private async Task<(BackupJob? Job, string? Code)> FindAsync(CurrentPrincipal principal, Guid jobId, CancellationToken ct)
    {
        var (job, code) = await support.FindOwnJobAsync(principal, jobs, jobId, Name, null, ct);
        if (job is null) return (null, code);
        return await JobApprovals.CanReadAsync(support, principal, job.DeviceRootNodeId.Value, ct) ? (job, null) : (null, JobErrorCodes.JobNotFound);
    }

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal principal, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } jobId) return JobApprovals.Rejected(JobErrorCodes.InvalidRequest);
        var (job, code) = await FindAsync(principal, jobId, ct);
        if (job is null) return JobApprovals.Rejected(code!);
        return JobApprovals.Ok([job.DeviceRootNodeId.Value], await FingerprintAsync(parameters, ct),
            $"Eliminar el Job {DisplayText.Quote(job.Name)}; los archivos ya copiados se conservan");
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } jobId) return JobApprovals.Gone();
        var (job, _) = await FindAsync(approver, jobId, ct);
        if (job is null) return JobApprovals.Gone();
        var (device, _) = await support.LoadOwnDeviceAsync(approver, job.DeviceId.Value, requireActive: false, Name, null, ct);
        if (device is null) return JobApprovals.Gone();
        var view = JobView.Of(job, "", false, null);
        List<object> details =
        [
            JobApprovals.Detail("Job", DisplayText.Clean(job.Name)),
            JobApprovals.Detail("Dispositivo", DisplayText.Clean(device.Name)),
            JobApprovals.Detail("Pauta", JobApprovals.ScheduleText(view.Schedule)),
            .. view.Sources.Select(s => JobApprovals.Detail("Origen", JobApprovals.Quoted(s.ClientPath))),
        ];
        return JobApprovals.View([await JobApprovals.DestinationAsync(support, approver, view.TargetFolderId, ct)], details, []);
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        var jobId = Parse(parameters);
        var job = jobId is { } id ? await jobs.GetAsync(new BackupJobId(id), ct) : null;
        return job is null || job.IsDeleted
            ? JobApprovals.Print(new { jobId, missing = true })
            : JobApprovals.Print(new { jobId = job.Id.Value, revision = job.Revision, targetNodeId = job.TargetFolderNodeId.Value, enabled = job.Enabled });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } jobId) return JobApprovals.Failed(JobErrorCodes.InvalidRequest);
        try
        {
            var outcome = await manage.DeleteAsync(approver, jobId, null, ct);
            return outcome.IsOk ? JobApprovals.Succeeded(new { jobId, deleted = true }) : JobApprovals.Failed(outcome.Code!);
        }
        catch (BackupDomainException e)
        {
            return JobApprovals.Failed(e.Code);
        }
    }
}

public sealed class CancelRunApproval(JobSupport support, IBackupRunRepository runs, IBackupJobRepository jobs, CancelRun cancel) : IApprovalOperation
{
    private const string Name = "backup.cancel_run";

    public string Operation => Name;
    public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;

    private static Guid? Parse(JsonElement parameters) => JobApprovals.Parse<CancelRunParams>(parameters)?.RunId;

    /// <summary>Only the own runs: a superadmin could cancel another user's by REST, never through an AI request.</summary>
    private async Task<BackupRun?> FindAsync(CurrentPrincipal principal, Guid runId, CancellationToken ct)
    {
        var run = await runs.GetAsync(new BackupRunId(runId), ct);
        if (run is null) return null;
        if (run.UserId.Value != principal.UserId)
        {
            await support.DeniedAsync(principal, "runs.cancel", JobErrorCodes.RunNotFound, null, runId, null, ct);
            return null;
        }
        return await JobApprovals.CanReadAsync(support, principal, run.DeviceRootNodeId.Value, ct) ? run : null;
    }

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal principal, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } runId) return JobApprovals.Rejected(JobErrorCodes.InvalidRequest);
        var run = await FindAsync(principal, runId, ct);
        if (run is null) return JobApprovals.Rejected(JobErrorCodes.RunNotFound);
        // Over since it was asked: approving ends in approval_target_changed (backup.md 17.2), not in the code of asking.
        if (run.IsTerminal) return new ApprovalPreparation.Rejected(JobErrorCodes.RunNotActive) { TargetChanged = true };
        var job = await jobs.GetAsync(run.JobId, ct);
        var root = run.DeviceRootNodeId.Value;
        return JobApprovals.Ok([root], await FingerprintAsync(parameters, ct),
            "Cancelar la Ejecución en curso" + (job is null ? "" : $" del Job {DisplayText.Quote(job.Name)}"));
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } runId) return JobApprovals.Gone();
        var run = await FindAsync(approver, runId, ct);
        if (run is null) return JobApprovals.Gone();
        var job = await jobs.GetAsync(run.JobId, ct);
        var (device, _) = await support.LoadOwnDeviceAsync(approver, run.DeviceId.Value, requireActive: false, Name, null, ct);
        if (job is null || device is null) return JobApprovals.Gone();
        var view = JobView.Of(job, "", false, null);
        List<object> details =
        [
            JobApprovals.Detail("Job", DisplayText.Clean(job.Name)),
            JobApprovals.Detail("Dispositivo", DisplayText.Clean(device.Name)),
            JobApprovals.Detail("Pauta", JobApprovals.ScheduleText(view.Schedule)),
            .. view.Sources.Select(s => JobApprovals.Detail("Origen", JobApprovals.Quoted(s.ClientPath))),
        ];
        return JobApprovals.View([await JobApprovals.DestinationAsync(support, approver, run.DeviceRootNodeId.Value, ct)], details, []);
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        var runId = Parse(parameters);
        var run = runId is { } id ? await runs.GetAsync(new BackupRunId(id), ct) : null;
        return run is null
            ? JobApprovals.Print(new { runId, missing = true })
            : JobApprovals.Print(new { runId = run.Id.Value, active = run.IsActive });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } runId) return JobApprovals.Failed(JobErrorCodes.InvalidRequest);
        if (await FindAsync(approver, runId, ct) is null) return JobApprovals.Failed(JobErrorCodes.RunNotFound);
        try
        {
            var outcome = await cancel.CancelAsync(approver, runId, false, null, ct);
            return outcome.IsOk ? JobApprovals.Succeeded(new { runId, cancelled = true }) : JobApprovals.Failed(outcome.Code!);
        }
        catch (BackupDomainException e)
        {
            return JobApprovals.Failed(e.Code);
        }
    }
}

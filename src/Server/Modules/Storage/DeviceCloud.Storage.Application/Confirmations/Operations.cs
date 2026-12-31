using DeviceCloud.Storage.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Confirmations;

/// <summary>
/// The approvable operations of the destructive actions of Storage (storage.md 14.3, ADR-0036). <c>PrepareAsync</c> applies the refusals of the
/// use case with the principal of the AI; <c>ExecuteAsync</c> calls the use case with the principal of the approver, who is authorized again.
/// Every text is written here: nothing of it comes from the AI but the ids.
/// </summary>
public abstract class StorageApprovalOperation(DescribeApprovalTargets describe) : IConfirmableOperation
{
    /// <summary>The code of <c>invalid_request</c> of the approvals API, for parameters that are not the ids of the operation.</summary>
    private const string InvalidRequest = "invalid_request";

    protected sealed record Target(Guid NodeId, Guid VersionId);

    /// <summary>The sentence and, if it counts what is below, the count: the question says "contiene" and the request "contenía".</summary>
    protected sealed record Shown(string Sentence, TrashTarget Node, VersionTarget? Version, string? Count = null, bool Partial = false)
    {
        public string Question => Partial ? Whole : Count is null ? Sentence : $"{Sentence} (contiene {Count})";

        public string Summary => Partial ? Whole : Count is null ? Sentence : $"{Sentence} (contenía {Count} al pedirlo)";

        /// <summary>Without a number: some of what is below is hidden from the AI, and a count would tell of it.</summary>
        private string Whole => $"{Sentence} y todo su contenido, incluido el que esta IA no puede ver";
    }

    /// <summary>What <see cref="CheckAsync"/> shows, with what the AI may be told of the count.</summary>
    private async Task<Shown> ToRequesterAsync(CurrentPrincipal requester, Target target, CancellationToken ct)
    {
        var shown = await CheckAsync(requester, target, ct);
        return shown.Count is null || await describe.ReadsAllBelowAsync(requester, target.NodeId, ct) ? shown : shown with { Partial = true };
    }

    public abstract string Operation { get; }
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;

    /// <summary>The counts of the result, which only who reads everything below the Node gets.</summary>
    protected virtual IReadOnlyList<string> Withholdable => [];

    public async Task<IReadOnlyList<string>> WithheldFromRequesterAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
        Withholdable.Count == 0
        || (Parse(parameters) is { } target && await describe.ReadsAllBelowAsync(requester, target.NodeId, ct))
            ? []
            : Withholdable;

    protected virtual bool TakesVersion => false;
    protected abstract string Warning { get; }

    protected DescribeApprovalTargets Describer => describe;

    /// <summary>The refusals that the use case would give, in its order; it throws <see cref="NodeException"/> or <see cref="StorageDomainException"/>.</summary>
    protected abstract Task<Shown> CheckAsync(CurrentPrincipal requester, Target target, CancellationToken ct);

    protected abstract Task<Shown> ShowAsync(CurrentPrincipal approver, Target target, CancellationToken ct);

    protected abstract Task<ApprovalExecution> RunAsync(CurrentPrincipal approver, Target target, CancellationToken ct);

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } target)
            return new ApprovalPreparation.Rejected(InvalidRequest);
        try
        {
            var shown = await ToRequesterAsync(requester, target, ct);
            return new ApprovalPreparation.Ok([target.NodeId], await FingerprintAsync(parameters, ct), shown.Summary);
        }
        catch (NodeException e)
        {
            return new ApprovalPreparation.Rejected(e.Code);
        }
        catch (StorageDomainException e)
        {
            return new ApprovalPreparation.Rejected(e.Code);
        }
    }

    public async Task<ConfirmationPreview> PreviewAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } target)
            return new ConfirmationPreview.Rejected(InvalidRequest);
        try
        {
            var shown = await ToRequesterAsync(requester, target, ct);
            var (node, version) = (shown.Node, shown.Version);
            return new ConfirmationPreview.Ok(shown.Question, JsonSerializer.SerializeToElement(new
            {
                question = shown.Question,
                node.Path,
                nodeCount = shown.Partial ? (int?)null : node.NodeCount,
                sizeBytes = shown.Partial ? null : version?.SizeBytes ?? node.SizeBytes,
                fingerprint = await FingerprintAsync(parameters, ct),
            }));
        }
        catch (NodeException e)
        {
            return new ConfirmationPreview.Rejected(e.Code);
        }
        catch (StorageDomainException e)
        {
            return new ConfirmationPreview.Rejected(e.Code);
        }
    }

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } target)
            return Gone();
        Shown shown;
        try
        {
            shown = await ShowAsync(approver, target, ct);
        }
        catch (NodeException)
        {
            return Gone();
        }

        var (node, version) = (shown.Node, shown.Version);
        var details = new List<object> { new { label = "Espacio", value = DisplayText.Clean(node.SpaceName) } };
        if (version is not null)
            details.Add(new { label = "Versión subida (UTC)", value = Date(version.UploadedAt) });
        var seen = new Dictionary<string, object>
        {
            ["role"] = "target",
            ["kind"] = node.IsFile ? "file" : "folder",
            ["name"] = DisplayText.Clean(node.Name),
            ["path"] = TrimmedPath.Of(node.Path.Select(p => DisplayText.Clean(p))),
        };
        if (node.FileCount is { } files)
            seen["fileCount"] = files;
        if ((version?.SizeBytes ?? node.SizeBytes) is { } size)
            seen["sizeBytes"] = size;
        // The Nodes below are not listed, but a change in how many there are shows the request again (approval_stale).
        return View(new[] { seen }, details, Warning, node.NodeCount);
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } target)
            return JsonSerializer.SerializeToElement(Array.Empty<object>());
        return JsonSerializer.SerializeToElement(new[] { await describe.FingerprintAsync(target.NodeId, TakesVersion ? target.VersionId : null, ct) });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } target)
            return new ApprovalExecution.Failed(InvalidRequest);
        try
        {
            return await RunAsync(approver, target, ct);
        }
        catch (NodeException e)
        {
            return new ApprovalExecution.Failed(e.Code);
        }
        catch (StorageDomainException e)
        {
            return new ApprovalExecution.Failed(e.Code);
        }
    }

    private Target? Parse(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != (TakesVersion ? 2 : 1))
            return null;
        if (Id("nodeId") is not { } node)
            return null;
        if (!TakesVersion)
            return new Target(node, Guid.Empty);
        return Id("versionId") is { } version ? new Target(node, version) : null;

        Guid? Id(string name) =>
            parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) ? id : null;
    }

    /// <summary>Nothing is told about a target that is gone or that the approver cannot read.</summary>
    private static ApprovalView Gone() => View(Array.Empty<object>(), [], "El elemento ya no existe o no tienes acceso a él.", 0);

    private static ApprovalView View(object targets, List<object> details, string warning, int nodeCount)
    {
        var content = JsonSerializer.SerializeToElement(new { targets, details, warnings = new[] { warning } });
        return new ApprovalView(content, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { content, nodeCount }))));
    }

    protected static string Date(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"la carpeta «x» de «Space»" or "el fichero «x» de «Space»".</summary>
    protected static string Named(TrashTarget node) =>
        $"{(node.IsFile ? "el fichero" : "la carpeta")} {DisplayText.Quote(node.Name)} de {DisplayText.Quote(node.SpaceName)}";

    protected static string Count(long count, string one, string many) => $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? one : many)}";
}

/// <summary><c>storage.trash_node</c>: <see cref="NodeTrash.TrashAsync"/>.</summary>
public sealed class TrashNodeApproval(DescribeApprovalTargets describe, NodeTrash trash, NodeApprovalChecks checks) : StorageApprovalOperation(describe)
{
    public override string Operation => "storage.trash_node";
    protected override IReadOnlyList<string> Withholdable => ["nodeCount"];
    protected override string Warning => "Irá a la papelera, desde donde se puede restaurar mientras no se purgue.";

    protected override async Task<Shown> CheckAsync(CurrentPrincipal requester, Target target, CancellationToken ct)
    {
        var node = await checks.RequireAsync(requester, target.NodeId, [NodeActions.Delete], ct);
        TreePolicy.ValidateTrash(node);
        return await ShowAsync(requester, target, ct);
    }

    protected override async Task<Shown> ShowAsync(CurrentPrincipal approver, Target target, CancellationToken ct)
    {
        var node = await Describer.DescribeTrashTargetAsync(approver, target.NodeId, null, ct);
        var count = node.FileCount is { } files ? Count(files, "fichero", "ficheros") : null;
        return new Shown($"Enviar a la papelera {Named(node)}", node, null, count);
    }

    protected override async Task<ApprovalExecution> RunAsync(CurrentPrincipal approver, Target target, CancellationToken ct)
    {
        var done = await trash.TrashAsync(approver, target.NodeId, null, ct);
        return new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(new { trashRootId = done.TrashRootId, nodeCount = done.NodeCount, expiresAt = done.ExpiresAt }));
    }
}

/// <summary><c>storage.delete_version</c>: <see cref="VersionManagement.DeleteAsync"/> with <c>confirm: true</c>.</summary>
public sealed class DeleteVersionApproval(DescribeApprovalTargets describe, VersionManagement versions, NodeApprovalChecks checks) : StorageApprovalOperation(describe)
{
    public override string Operation => "storage.delete_version";
    protected override bool TakesVersion => true;
    protected override string Warning => "La Versión se eliminará definitivamente: no se puede recuperar.";

    protected override async Task<Shown> CheckAsync(CurrentPrincipal requester, Target target, CancellationToken ct)
    {
        var node = await checks.RequireAsync(requester, target.NodeId, [NodeActions.Delete, NodeActions.History], ct);
        if (node.Kind != NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFile);
        if (node.IsTrashed)
            throw new StorageDomainException(StorageErrorCodes.NodeInTrash);
        var shown = await ShowAsync(requester, target, ct);
        return shown.Version!.IsCurrent ? throw new StorageDomainException(StorageErrorCodes.CannotDeleteCurrentVersion) : shown;
    }

    protected override async Task<Shown> ShowAsync(CurrentPrincipal approver, Target target, CancellationToken ct)
    {
        var version = await Describer.DescribeVersionTargetAsync(approver, target.NodeId, target.VersionId, null, ct);
        // Seconds and size: two Versions of the same minute must not read the same.
        var uploaded = version.UploadedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return new Shown($"Eliminar la Versión del {uploaded} ({Count(version.SizeBytes, "byte", "bytes")}) de {DisplayText.Quote(version.File.Name)}",
            version.File, version);
    }

    protected override async Task<ApprovalExecution> RunAsync(CurrentPrincipal approver, Target target, CancellationToken ct)
    {
        await versions.DeleteAsync(approver, target.NodeId, target.VersionId, confirm: true, null, ct);
        return new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(new { nodeId = target.NodeId, versionId = target.VersionId }));
    }
}

/// <summary><c>storage.purge_trashed_node</c>: <see cref="PurgeTrash.PurgeNodeAsync"/> with <c>confirm: true</c>.</summary>
public sealed class PurgeTrashedNodeApproval(DescribeApprovalTargets describe, PurgeTrash purge, NodeApprovalChecks checks) : StorageApprovalOperation(describe)
{
    public override string Operation => "storage.purge_trashed_node";
    protected override IReadOnlyList<string> Withholdable => ["nodesPurged", "versionsPurged", "bytesFreed"];
    protected override string Warning => "Se eliminará definitivamente, con sus Versiones: no se puede recuperar.";

    protected override async Task<Shown> CheckAsync(CurrentPrincipal requester, Target target, CancellationToken ct)
    {
        var node = await checks.RequireAsync(requester, target.NodeId, [NodeActions.Delete], ct);
        if (!node.IsTrashed)
            throw new StorageDomainException(StorageErrorCodes.NotInTrash);
        if (node.TrashRootId != node.Id)
            throw new StorageDomainException(StorageErrorCodes.NotATrashRoot);
        return await ShowAsync(requester, target, ct);
    }

    protected override async Task<Shown> ShowAsync(CurrentPrincipal approver, Target target, CancellationToken ct)
    {
        var node = await Describer.DescribeTrashTargetAsync(approver, target.NodeId, null, ct);
        var count = node.IsFile ? null : Count(node.NodeCount - 1, "elemento", "elementos");
        return new Shown($"Eliminar definitivamente de la papelera {Named(node)}", node, null, count);
    }

    /// <summary>A purge that breaks off after a committed batch answers <c>purge_in_progress</c> with what is already gone; the daily purge finishes it.</summary>
    protected override async Task<ApprovalExecution> RunAsync(CurrentPrincipal approver, Target target, CancellationToken ct)
    {
        PurgedSoFar? purged = null;
        try
        {
            await purge.PurgeNodeAsync(approver, target.NodeId, confirm: true, null, ct, soFar => purged = soFar);
        }
        catch (Exception e) when (purged is not null && e is not NodeException)
        {
            return new ApprovalExecution.Failed(StorageErrorCodes.PurgeInProgress,
                JsonSerializer.SerializeToElement(new { nodesPurged = purged.Nodes, versionsPurged = purged.Versions, bytesFreed = purged.Bytes }));
        }
        return new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(new { nodeId = target.NodeId }));
    }
}

/// <summary>The first steps of every destructive use case: no Device, the Node exists and each action is allowed.</summary>
public sealed class NodeApprovalChecks(Ports.INodeRepository nodes, NodeAccessGuard guard)
{
    public async Task<Node> RequireAsync(CurrentPrincipal principal, Guid nodeId, string[] actions, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, null, ct);
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        foreach (var action in actions)
        {
            var access = await guard.RequireAsync(principal, action, nodeId, null, ct);
            if (!access.IsAllowed)
                throw new NodeException(access.ErrorCode!);
        }
        return node;
    }
}

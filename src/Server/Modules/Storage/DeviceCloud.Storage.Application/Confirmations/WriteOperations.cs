using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

using DeviceCloud.Storage.Application.Settings;

namespace DeviceCloud.Storage.Application.Confirmations;

/// <summary>
/// <c>storage.write_inline_file</c>: <see cref="WriteInlineFile"/> with the content already stored (storage.md 14.1, N9). The parameters are built by
/// the server from <see cref="WriteInlineFile.StoreAsync"/>, never from a hash that the AI sends.
/// </summary>
public sealed class WriteInlineFileApproval(StorageIngestion ingestion, DescribeApprovalTargets describe, IBlobStore blobStore,
    IStorageSettings settings) : IConfirmableOperation
{
    /// <summary>The limit of mcp.md 6.3 (N9).</summary>
    public const int MaxPendingPerCredential = 2;
    public const string TooManyPendingCode = "write_too_many_pending";

    /// <summary>Each refused or cancelled write leaves its Blob until the GC takes it: past these within the grace period, no more (mcp.md 6.3).</summary>
    public const int MaxUnsuccessfulPerCredential = 20;

    int? IApprovalOperation.MaxPendingPerCredential => MaxPendingPerCredential;
    (int Max, TimeSpan Window)? IApprovalOperation.UnsuccessfulLimit => (MaxUnsuccessfulPerCredential, settings.Current.BlobGcGracePeriod);
    string? IApprovalOperation.TooManyPendingCode => TooManyPendingCode;

    private const int PreviewCharacters = 500;
    private const int PreviewBytes = 4 * 1024;

    private sealed record Write(InlineWriteRequest Request, BlobHash Hash, long Size);

    public string Operation => "storage.write_inline_file";
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;

    /// <summary>The question of the two layers. It does not need the Blob: the content is stored only if the write goes ahead.</summary>
    public async Task<ConfirmationPreview> PreviewAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } write)
            return new ConfirmationPreview.Rejected(ApprovalTexts.InvalidRequest);
        try
        {
            var plan = await ingestion.CheckInlineAsync(requester, write.Request, write.Hash, write.Size, fromAi: true, null, ct);
            var (question, aiText) = await SentenceAsync(requester, write, plan, asking: true, ct);
            // A new File never loses anything; should the File go between the two looks, the name of the AI goes apart, at the end.
            if (aiText is not null)
                question += "\nNombre indicado por la IA: " + DisplayText.Quote(plan.Name.Value);
            return new ConfirmationPreview.Ok(question, JsonSerializer.SerializeToElement(new
            {
                question,
                affectedVersions = plan.Lost.Count,
                replaces = plan.Replaces,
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

    /// <summary>The sentence of a write: <paramref name="asking"/> for the person now, otherwise for the summary that is stored.</summary>
    private async Task<(string Sentence, AiText? AiText)> SentenceAsync(CurrentPrincipal requester, Write write, InlinePlan plan, bool asking,
        CancellationToken ct)
    {
        if (plan.File is { } file)
        {
            var quoted = DisplayText.Quote(file.Name.Value);
            if (plan.Replaces)
                return ($"Sustituir el contenido de {quoted}: {ApprovalTexts.CurrentContentLost(plan.Lost.Count, asking)}", null);
            if (plan.Lost.Count == 0)
                return ($"Guardar una Versión nueva de {quoted}", null);
            return (asking
                ? ApprovalTexts.Warning(plan.Lost.Count, file.Name.Value)
                : $"Guardar una Versión nueva de {quoted}: {ApprovalTexts.LosingWhenAsked(plan.Lost.Count)}", null);
        }

        var folder = await describe.DescribeTrashTargetAsync(requester, write.Request.ParentId, null, ct);
        return ($"Crear un fichero en la carpeta {DisplayText.Quote(folder.Name)} de {DisplayText.Quote(folder.SpaceName)} con el nombre indicado por la IA",
            AiText.Of(("Nombre del fichero", plan.Name.Value)));
    }

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } write)
            return new ApprovalPreparation.Rejected(ApprovalTexts.InvalidRequest);
        try
        {
            var plan = await ingestion.CheckInlineAsync(requester, write.Request, write.Hash, write.Size, fromAi: true, null, ct);
            if (!await ingestion.HasBlobAsync(write.Hash, write.Size, ct))
                return new ApprovalPreparation.Rejected(NodeErrorCodes.BlobUnavailable);
            var (summary, aiText) = await SentenceAsync(requester, write, plan, asking: false, ct);
            Guid[] targets = plan.File is { } existing ? [write.Request.ParentId, existing.Id.Value] : [write.Request.ParentId];
            return new ApprovalPreparation.Ok(targets, await FingerprintAsync(parameters, ct), summary, aiText);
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

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } write
            || await ingestion.PlanStateAsync(write.Request.ParentId, write.Request.Name, write.Request.NamePolicy, write.Hash, write.Size, ct) is not { } plan)
            return ApprovalTexts.Gone();
        TrashTarget target;
        try
        {
            target = await describe.DescribeTrashTargetAsync(approver, plan.File?.Id.Value ?? write.Request.ParentId, null, ct);
        }
        catch (NodeException)
        {
            return ApprovalTexts.Gone();
        }

        var seen = new
        {
            role = "target",
            kind = target.IsFile ? "file" : "folder",
            name = DisplayText.Clean(target.Name),
            path = TrimmedPath.Of(target.Path.Select(p => DisplayText.Clean(p))),
        };
        var (preview, truncated) = await ingestion.HasBlobAsync(write.Hash, write.Size, ct) ? await SnippetAsync(write, ct) : (null, false);
        return ApprovalTexts.View(new
        {
            targets = new[] { seen },
            content = new { size = write.Size, sha256 = write.Hash.Value, preview, previewTruncated = truncated },
            details = new[] { new { label = "Espacio", value = DisplayText.Clean(target.SpaceName) } },
            warnings = ApprovalTexts.LossWarnings(plan.Lost.Count, plan.Replaces, target.Name),
        });
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } write
            || await ingestion.PlanStateAsync(write.Request.ParentId, write.Request.Name, write.Request.NamePolicy, write.Hash, write.Size, ct) is not { } plan)
            return JsonSerializer.SerializeToElement(Array.Empty<object>());
        return JsonSerializer.SerializeToElement(new[]
        {
            new
            {
                parentId = plan.Parent.Id.Value,
                grandParentId = plan.Parent.ParentId?.Value,
                parentName = plan.Parent.Name.Value,
                parentState = plan.Parent.State.ToString(),
                underDeviceRoot = plan.UnderDeviceRoot,
                fileId = plan.File?.Id.Value,
                currentVersionId = plan.CurrentVersionId,
                lost = plan.Lost,
            },
        });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } write)
            return new ApprovalExecution.Failed(ApprovalTexts.InvalidRequest);
        try
        {
            if (!await ingestion.HasBlobAsync(write.Hash, write.Size, ct))
                return new ApprovalExecution.Failed(NodeErrorCodes.BlobUnavailable);
            var expected = await ingestion.CheckInlineAsync(approver, write.Request, write.Hash, write.Size, fromAi: true, null, ct);
            var done = await ingestion.CommitInlineAsync(approver, write.Request, write.Hash, write.Size, fromAi: true, locked =>
            {
                var current = locked.Existing.FirstOrDefault(v => v.IsCurrent)?.Id.Value;
                var sameFile = locked.FileCreated
                    ? expected.File is null
                    : expected.File?.Id == locked.File.Id && expected.CurrentVersionId == current;
                if (!sameFile || locked.Lost.Any(v => !expected.Lost.Contains(v.Id.Value)))
                    throw new NodeException(ApprovalTexts.TargetChanged);
            }, ct);
            return new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(new
            {
                nodeId = done.NodeId,
                versionId = done.VersionId,
                finalName = done.FinalName,
                isCurrent = done.IsCurrent,
            }));
        }
        catch (NodeException e)
        {
            return ApprovalTexts.Failed(e);
        }
        catch (StorageDomainException e)
        {
            return new ApprovalExecution.Failed(e.Code);
        }
    }

    /// <summary>The start of the content, only when it is UTF-8 text; a bounded prefix is read.</summary>
    private async Task<(string? Preview, bool Truncated)> SnippetAsync(Write write, CancellationToken ct)
    {
        var buffer = new byte[(int)Math.Min(write.Size, PreviewBytes)];
        await using (var stream = await blobStore.OpenReadAsync(write.Hash, null, ct))
            await stream.ReadExactlyAsync(buffer, ct);
        var cut = write.Size > buffer.Length;
        var chars = new char[buffer.Length];
        int count;
        try
        {
            // Without flush a character cut at the end of the prefix is left out instead of being invalid.
            count = new UTF8Encoding(false, true).GetDecoder().GetChars(buffer, chars, flush: !cut);
        }
        catch (DecoderFallbackException)
        {
            return (null, false);
        }
        var text = new string(chars, 0, count);
        if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r')))
            return (null, false);
        var clean = DisplayText.Clean(text, int.MaxValue);
        var preview = DisplayText.Clean(text, PreviewCharacters, "");
        return (preview, cut || preview.Length < clean.Length);
    }

    private static Write? Parse(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != 5)
            return null;
        NamePolicy? policy = Text("onConflict") switch
        {
            "fail" => NamePolicy.FailIfExists,
            "keep_both" => NamePolicy.CreateWithSuffix,
            "new_version" => NamePolicy.AddVersion,
            _ => null,
        };
        if (policy is null || Text("name") is not { } name || !BlobHash.TryParse(Text("sha256"), out var hash)
            || !Guid.TryParse(Text("parentId"), out var parent)
            || !parameters.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out var bytes) || bytes < 0)
            return null;
        return new Write(new InlineWriteRequest(parent, name, policy.Value), hash, bytes);

        string? Text(string property) =>
            parameters.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}

/// <summary><c>storage.restore_version</c>: <see cref="VersionManagement.RestoreAsync"/> after its preview.</summary>
public sealed class RestoreVersionApproval(DescribeApprovalTargets describe, VersionManagement versions) : IConfirmableOperation
{
    public string Operation => "storage.restore_version";
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;

    public async Task<ConfirmationPreview> PreviewAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not var (node, version))
            return new ConfirmationPreview.Rejected(ApprovalTexts.InvalidRequest);
        try
        {
            var (question, lost, replaces) = await SentenceAsync(requester, node, version, asking: true, ct);
            return new ConfirmationPreview.Ok(question, JsonSerializer.SerializeToElement(new
            {
                question,
                affectedVersions = lost,
                replaces,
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

    /// <summary>Refuses as the restore of an AI does and says what it would lose, for the question and for the stored summary.</summary>
    private async Task<(string Sentence, int Lost, bool Replaces)> SentenceAsync(CurrentPrincipal requester, Guid node, Guid version, bool asking,
        CancellationToken ct)
    {
        var lost = await versions.PreviewRestoreAsync(requester, node, version, null, ct);
        // Every request is the AI's; the preview goes first, so a File it cannot see stays node_not_found.
        if (await versions.IsUnderDeviceRootAsync(node, ct))
            throw new NodeException(NodeErrorCodes.DeviceRootReadOnlyForAi);
        var target = await describe.DescribeVersionTargetAsync(requester, node, version, null, ct);
        var replaces = await versions.ReplacesOnRestoreAsync(node, ct);
        var loss = replaces ? $": {ApprovalTexts.CurrentContentLost(lost, asking)}"
            : lost > 0 ? $": {(asking ? ApprovalTexts.Losing(lost) : ApprovalTexts.LosingWhenAsked(lost))}" : "";
        return ($"Restaurar una Versión anterior de {DisplayText.Quote(target.File.Name)} de {DisplayText.Quote(target.File.SpaceName)}" + loss,
            lost, replaces);
    }

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not var (node, version))
            return new ApprovalPreparation.Rejected(ApprovalTexts.InvalidRequest);
        try
        {
            var (summary, _, _) = await SentenceAsync(requester, node, version, asking: false, ct);
            return new ApprovalPreparation.Ok([node], await FingerprintAsync(parameters, ct), summary);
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

    public async Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not var (node, version))
            return ApprovalTexts.Gone();
        try
        {
            var lost = await versions.PreviewRestoreAsync(approver, node, version, null, ct);
            var target = await describe.DescribeVersionTargetAsync(approver, node, version, null, ct);
            var seen = new
            {
                role = "target",
                kind = "file",
                name = DisplayText.Clean(target.File.Name),
                path = TrimmedPath.Of(target.File.Path.Select(p => DisplayText.Clean(p))),
                sizeBytes = target.SizeBytes,
            };
            return ApprovalTexts.View(new
            {
                targets = new[] { seen },
                details = new[]
                {
                    new { label = "Espacio", value = DisplayText.Clean(target.File.SpaceName) },
                    new { label = "Versión subida (UTC)", value = target.UploadedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) },
                },
                warnings = ApprovalTexts.LossWarnings(lost, await versions.ReplacesOnRestoreAsync(node, ct), target.File.Name),
            });
        }
        catch (NodeException)
        {
            return ApprovalTexts.Gone();
        }
    }

    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not var (node, version))
            return JsonSerializer.SerializeToElement(Array.Empty<object>());
        IReadOnlyList<Guid> lost;
        try
        {
            lost = await versions.LostByRestoreAsync(node, version, ct);
        }
        catch (StorageDomainException)
        {
            lost = [];
        }
        return JsonSerializer.SerializeToElement(new object[] { await describe.FingerprintAsync(node, version, ct), lost });
    }

    public async Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not var (node, version))
            return new ApprovalExecution.Failed(ApprovalTexts.InvalidRequest);
        try
        {
            var expected = await versions.LostByRestoreAsync(node, version, ct);
            var restored = await versions.RestoreCheckedAsync(approver, node, version, lost =>
            {
                if (lost.Any(v => !expected.Contains(v)))
                    throw new NodeException(ApprovalTexts.TargetChanged);
            }, refuseDeviceRoot: true, null, ct);
            return new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(new { nodeId = restored.NodeId, versionId = restored.VersionId }));
        }
        catch (NodeException e)
        {
            return ApprovalTexts.Failed(e);
        }
        catch (StorageDomainException e)
        {
            return new ApprovalExecution.Failed(e.Code);
        }
    }

    private static (Guid Node, Guid Version)? Parse(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != 2)
            return null;
        if (Id("nodeId") is not { } node || Id("versionId") is not { } version)
            return null;
        return (node, version);

        Guid? Id(string name) =>
            parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) ? id : null;
    }
}

/// <summary>What the two operations of this file show and answer.</summary>
internal static class ApprovalTexts
{
    public const string InvalidRequest = "invalid_request";
    public const string TargetChanged = "approval_target_changed";

    public static string Losing(int lost) => lost == 1
        ? "se perderá 1 Versión anterior"
        : $"se perderán {lost.ToString(CultureInfo.InvariantCulture)} Versiones anteriores";

    /// <summary>For the stored summary, which outlives the count: it says when it was true.</summary>
    public static string LosingWhenAsked(int lost) => lost == 1
        ? "al pedirlo se iba a perder 1 Versión anterior"
        : $"al pedirlo se iban a perder {lost.ToString(CultureInfo.InvariantCulture)} Versiones anteriores";

    public static string Warning(int lost, string fileName) => $"S{Losing(lost)[1..]} de {DisplayText.Quote(fileName)}";

    /// <summary>A folder without versioning loses the current content; <paramref name="lost"/> counts it among the Versions.</summary>
    public static string CurrentContentLost(int lost, bool asking) =>
        "la carpeta no guarda Versiones y el contenido actual se perderá"
        + (lost > 1 ? $"; además, {(asking ? Losing(lost - 1) : LosingWhenAsked(lost - 1))}" : "");

    /// <summary>A refusal of the execution with its data, such as the scope of a quota.</summary>
    public static ApprovalExecution.Failed Failed(NodeException e) => new(e.Code,
        e.Extensions is { } details ? JsonSerializer.SerializeToElement(details) : null);

    public static string[] LossWarnings(int lost, bool replaces, string fileName)
    {
        if (!replaces)
            return lost > 0 ? [Warning(lost, fileName)] : [];
        var current = $"La carpeta no guarda Versiones: se perderá el contenido actual de {DisplayText.Quote(fileName)}";
        return lost > 1 ? [current, Warning(lost - 1, fileName)] : [current];
    }

    public static ApprovalView Gone() => View(new
    {
        targets = Array.Empty<object>(),
        details = Array.Empty<object>(),
        warnings = new[] { "El elemento ya no existe o no tienes acceso a él." },
    });

    public static ApprovalView View<T>(T value)
    {
        var content = JsonSerializer.SerializeToElement(value);
        return new ApprovalView(content, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content))));
    }
}

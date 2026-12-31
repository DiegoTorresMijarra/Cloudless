using DeviceCloud.Storage.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Confirmations;

/// <summary>How many candidates the calculation of new readers evaluates (<c>Mcp:SharingDelta:MaxPrincipals</c>, mcp.md 5.6).</summary>
public sealed record SharingDeltaSettings(int MaxPrincipals = 200)
{
    public const int MinPrincipals = 10;
    public const int MaxAllowedPrincipals = 5000;
}

/// <summary>
/// <c>storage.move_node</c> (issue 0302, mcp.md 4.2 and 5.6): a move inside the Space that somebody else would gain access by, or that purges
/// Versions. Who would gain it is only in the view of the approver; the request, its result and its errors carry at most the number.
/// </summary>
public sealed class MoveNodeApproval(DescribeApprovalTargets describe, NodeMoves moves, INodeRepository nodes,
    IAuthorizationQueries queries, SharingDeltaSettings sharing) : IConfirmableOperation
{
    private const int MaxShownReaders = 20;
    private const string MaybeIncomplete = "La lista de personas puede estar incompleta.";

    public string Operation => "storage.move_node";
    public ApprovalOperationKind Kind => ApprovalOperationKind.TwoLayer;

    private sealed record Parameters(Guid NodeId, Guid? ParentId, string? Name);

    private sealed record Readers(IReadOnlyList<NewReader> Users, bool Incomplete);

    /// <summary>What the approved view said would happen: it may happen less, never more.</summary>
    private sealed record Shown(int Versions, IReadOnlyList<Guid> Readers, bool Incomplete);

    /// <summary>What <see cref="MoveWithoutAskingAsync"/> did.</summary>
    public sealed record Moved(Guid NodeId, Guid ParentId, string Name);

    /// <summary>
    /// Moves or renames when there is nothing to ask a person: nobody new would read the Node and no Version would be purged.
    /// <c>null</c> otherwise, with nothing changed. A rename does not look at who reads.
    /// </summary>
    public async Task<Moved?> MoveWithoutAskingAsync(CurrentPrincipal requester, Guid nodeId, Guid? parentId, string? name, CancellationToken ct)
    {
        var preview = await LookAsync(requester, new Parameters(nodeId, parentId, name), ct);
        if (preview.AffectedVersions > 0)
            return null;
        if (Moves(preview))
        {
            var readers = await ReadersAsync(preview, ct);
            if (readers.Incomplete || readers.Users.Count > 0)
                return null;
        }

        try
        {
            // Without a parent when it only renames: a Node somebody else has just moved is not taken back.
            await moves.MoveWithinSpaceAsync(requester, nodeId, new UpdateNodeCommand(name, Moves(preview) ? parentId : null), null, ct);
        }
        catch (NodeException e) when (e.Code == NodeErrorCodes.ConfirmationRequired)
        {
            return null;
        }

        return new Moved(nodeId, preview.ParentId.Value, preview.Name);
    }

    public async Task<ConfirmationPreview> PreviewAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } wanted)
            return new ConfirmationPreview.Rejected(ApprovalTexts.InvalidRequest);
        try
        {
            var preview = await LookAsync(requester, wanted, ct);
            var name = DisplayText.Quote((await ShownAsync(requester, wanted.NodeId, ct)).Name);
            var readers = Moves(preview) ? await ReadersAsync(preview, ct) : new Readers([], false);
            var more = readers.Incomplete ? $"Puede que más personas puedan ver {name}"
                : readers.Users.Count == 1 ? $"1 persona más podrá ver {name}"
                : readers.Users.Count > 1 ? $"{readers.Users.Count.ToString(CultureInfo.InvariantCulture)} personas más podrán ver {name}"
                : null;
            var question = preview.AffectedVersions == 0 ? more ?? $"Mover {name}"
                : more is null ? $"Mover {name}: {ApprovalTexts.Losing(preview.AffectedVersions)}"
                : $"{more} y {ApprovalTexts.Losing(preview.AffectedVersions)}";
            // Where it goes and what it will be called: the person accepts the whole change, not only who will read it.
            var renamed = wanted.Name is not null && preview.Name != preview.Node.Name.Value;
            if (Moves(preview))
                question += $". Se moverá a {DisplayText.Quote((await ShownAsync(requester, preview.ParentId!.Value, ct)).Name)}"
                    + (renamed ? " y se renombrará con el nombre indicado por la IA" : "");
            else if (renamed)
                question += ". Se renombrará con el nombre indicado por la IA";
            if (renamed)
                question += $"\nNombre indicado por la IA: {DisplayText.Quote(preview.Name)}";
            return new ConfirmationPreview.Ok(question, JsonSerializer.SerializeToElement(new
            {
                question,
                readers = readers.Users.Select(r => r.UserId).Order().ToArray(),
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

    public async Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
    {
        if (Parse(parameters) is not { } wanted)
            return new ApprovalPreparation.Rejected(ApprovalTexts.InvalidRequest);
        try
        {
            var preview = await LookAsync(requester, wanted, ct);
            var node = await ShownAsync(requester, wanted.NodeId, ct);
            var renamed = wanted.Name is not null && preview.Name != preview.Node.Name.Value;
            string summary;
            if (Moves(preview))
            {
                var destination = await ShownAsync(requester, preview.ParentId.Value, ct);
                summary = $"Mover {DisplayText.Quote(node.Name)} a {DisplayText.Quote(destination.Name)}";
                if (renamed)
                    summary += " con el nombre indicado por la IA";
                var readers = await ReadersAsync(preview, ct);
                if (readers.Incomplete)
                    summary += "; puede que lo vea más gente";
                else if (readers.Users.Count > 0)
                    summary += readers.Users.Count == 1
                        ? "; al pedirlo, lo iba a ver 1 persona más"
                        : $"; al pedirlo, lo iban a ver {readers.Users.Count.ToString(CultureInfo.InvariantCulture)} personas más";
            }
            else
            {
                summary = $"Cambiar el nombre de {DisplayText.Quote(node.Name)} por el indicado por la IA";
            }
            if (preview.AffectedVersions > 0)
                summary += $"; {ApprovalTexts.LosingWhenAsked(preview.AffectedVersions)}";
            Guid[] targets = Moves(preview) ? [wanted.NodeId, preview.ParentId!.Value] : [wanted.NodeId];
            return new ApprovalPreparation.Ok(targets, await FingerprintAsync(parameters, ct), summary,
                renamed ? AiText.Of(("Nombre nuevo", preview.Name)) : null);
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
        if (Parse(parameters) is not { } wanted)
            return ApprovalTexts.Gone();
        try
        {
            var preview = await LookAsync(approver, wanted, ct);
            var node = await ShownAsync(approver, wanted.NodeId, ct);
            var targets = new List<object> { Target("source", node) };
            var readers = new Readers([], false);
            var warnings = new List<string>();
            if (Moves(preview))
            {
                targets.Add(Target("destination", await ShownAsync(approver, preview.ParentId.Value, ct)));
                readers = await ReadersAsync(preview, ct);
                if (readers.Users.Count > 0)
                {
                    var more = readers.Users.Count - MaxShownReaders;
                    warnings.Add("Lo podrán ver personas que hoy no lo ven" + (more > 0 ? $" (y {more.ToString(CultureInfo.InvariantCulture)} más)." : "."));
                }
                if (readers.Incomplete)
                    warnings.Add(MaybeIncomplete);
            }
            if (preview.AffectedVersions > 0)
                warnings.Add($"S{ApprovalTexts.Losing(preview.AffectedVersions)[1..]}");

            var content = JsonSerializer.SerializeToElement(new
            {
                targets,
                details = new[] { new { label = "Espacio", value = DisplayText.Clean(node.SpaceName) } },
                newReaders = readers.Users.Take(MaxShownReaders)
                    .Select(r => new { userName = DisplayText.Clean(r.UserName), displayName = DisplayText.Clean(r.DisplayName) })
                    .ToArray(),
                warnings,
            });
            // The hash also covers the readers that are not listed: any change shows the request again (approval_stale).
            var seen = JsonSerializer.SerializeToUtf8Bytes(new { content, readers = readers.Users.Select(r => r.UserId).Order().ToArray() });
            var shown = new Shown(preview.AffectedVersions, readers.Users.Select(r => r.UserId).ToArray(), readers.Incomplete);
            return new ApprovalView(content, Convert.ToHexStringLower(SHA256.HashData(seen)), JsonSerializer.SerializeToElement(shown));
        }
        catch (NodeException)
        {
            return ApprovalTexts.Gone();
        }
        catch (StorageDomainException)
        {
            return ApprovalTexts.Gone();
        }
    }

    /// <summary>Where the Node and the destination are and how they are called (storage.md 14.1); never who reads them.</summary>
    public async Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
    {
        var seen = new List<object>();
        if (Parse(parameters) is { } wanted)
        {
            var node = await nodes.GetAsync(new NodeId(wanted.NodeId), ct);
            var destination = wanted.ParentId is { } p ? await nodes.GetAsync(new NodeId(p), ct) : null;
            foreach (var item in new[] { node, destination })
                if (item is not null)
                    seen.Add(new { nodeId = item.Id.Value, parentId = item.ParentId?.Value, name = item.Name.NormalizedName, state = item.State.ToString() });
        }
        return JsonSerializer.SerializeToElement(seen);
    }

    public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
        ExecuteShownAsync(approver, parameters, null, ct);

    public async Task<ApprovalExecution> ExecuteShownAsync(CurrentPrincipal approver, JsonElement parameters, JsonElement? shown, CancellationToken ct)
    {
        if (Parse(parameters) is not { } wanted)
            return new ApprovalExecution.Failed(ApprovalTexts.InvalidRequest);
        try
        {
            var preview = await LookAsync(approver, wanted, ct);
            var seen = shown?.Deserialize<Shown>();
            if (seen is not null && Moves(preview))
            {
                var readers = await ReadersAsync(preview, ct);
                if (readers.Incomplete && !seen.Incomplete || readers.Users.Any(r => !seen.Readers.Contains(r.UserId)))
                    return new ApprovalExecution.Failed(ApprovalTexts.TargetChanged);
            }
            var versions = seen?.Versions ?? preview.AffectedVersions;
            // One call, one transaction: moving and renaming cannot be left half done.
            await moves.MoveWithinSpaceAsync(approver, wanted.NodeId,
                new UpdateNodeCommand(wanted.Name, wanted.ParentId, Confirm: versions > 0),
                purged =>
                {
                    if (purged > versions)
                        throw new NodeException(ApprovalTexts.TargetChanged);
                }, null, ct);
            return new ApprovalExecution.Succeeded(JsonSerializer.SerializeToElement(
                new { nodeId = wanted.NodeId, parentId = preview.ParentId.Value, name = preview.Name }));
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

    private static Parameters? Parse(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object)
            return null;
        Guid? nodeId = null, parentId = null;
        string? name = null;
        foreach (var property in parameters.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                return null;
            var text = property.Value.GetString()!;
            if (property.Name == "newName")
                name = text;
            else if (property.Name is "nodeId" or "newParentId" && Guid.TryParse(text, out var id))
            {
                if (property.Name == "nodeId")
                    nodeId = id;
                else
                    parentId = id;
            }
            else
                return null;
        }
        return nodeId is { } n && (parentId is not null || name is not null) ? new Parameters(n, parentId, name) : null;
    }

    private Task<MovePreview> LookAsync(CurrentPrincipal principal, Parameters wanted, CancellationToken ct) =>
        moves.PreviewMoveAsync(principal, wanted.NodeId, wanted.ParentId, wanted.Name, null, ct);

    private static bool Moves(MovePreview preview) => preview.Node.ParentId != preview.ParentId;

    private Task<TrashTarget> ShownAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) =>
        describe.DescribeTrashTargetAsync(principal, nodeId, null, ct);

    /// <summary>What cannot be calculated is warned about, never silenced.</summary>
    private async Task<Readers> ReadersAsync(MovePreview preview, CancellationToken ct)
    {
        try
        {
            var found = await queries.GetNewReadersAsync(preview.Node.Id.Value, preview.ParentId.Value, sharing.MaxPrincipals, ct);
            return new Readers(found.NewReaders, found.Truncated);
        }
        catch (Exception e) when (e is AuthorizationBusyException or TimeoutException || e.InnerException is TimeoutException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new Readers([], true);
        }
    }

    private static Dictionary<string, object> Target(string role, TrashTarget node)
    {
        var seen = new Dictionary<string, object>
        {
            ["role"] = role,
            ["kind"] = node.IsFile ? "file" : "folder",
            ["name"] = DisplayText.Clean(node.Name),
            ["path"] = TrimmedPath.Of(node.Path.Select(p => DisplayText.Clean(p))),
        };
        if (role == "source")
        {
            if (node.FileCount is { } files)
                seen["fileCount"] = files;
            if (node.SizeBytes is { } size)
                seen["sizeBytes"] = size;
        }
        return seen;
    }
}

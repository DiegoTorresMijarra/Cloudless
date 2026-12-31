using System.Buffers.Text;
using System.Globalization;
using System.Text;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Audit.Application.Queries;

/// <summary>
/// <c>GET /api/admin/audit</c> (issue 0090, authorization.md 8.4 and 10.4). The superadmin sees everything; an admin sees the entries of the Spaces
/// in its scope (assigned plus dynamic Q53) and of the users in its scope (as principal or as target). Filters only narrow: a filter that names
/// something out of scope never widens the visibility, so the answer is empty instead of revealing that the thing exists.
/// </summary>
public sealed class QueryAudit
{
    public const string Operation = "audit.query";
    public const int DefaultLimit = 100;
    private const int MaxActionLength = 128;
    private const int ResolveTargetsPageSize = 500;
    private const int ResolveTargetsMax = 10_000;

    private readonly IAuditQueries queries;
    private readonly IAdministrationScope scope;
    private readonly IIdentityQueries identity;
    private readonly IAuditLog audit;
    private readonly AuditQuerySettings settings;
    private readonly TimeProvider time;

    public QueryAudit(IAuditQueries queries, IAdministrationScope scope, IIdentityQueries identity, IAuditLog audit, AuditQuerySettings settings, TimeProvider time)
    {
        this.queries = queries;
        this.scope = scope;
        this.identity = identity;
        this.audit = audit;
        this.settings = settings;
        this.time = time;
    }

    public async Task<AuditQueryResult> ExecuteAsync(CurrentPrincipal caller, AuditQueryRequest request, CancellationToken ct)
    {
        if (!(caller.Type == PrincipalType.User && caller.SessionKind == SessionKind.Pwa))
        {
            await DenyAsync(caller, AuditQueryErrors.InteractiveSessionRequired, ct);
            return AuditQueryResult.Fail(AuditQueryErrors.InteractiveSessionRequired);
        }
        if (caller.Role is not (GlobalRole.Admin or GlobalRole.Superadmin))
        {
            await DenyAsync(caller, AuditQueryErrors.InsufficientRole, ct);
            return AuditQueryResult.Fail(AuditQueryErrors.InsufficientRole);
        }

        var now = time.GetUtcNow();
        if (!TryBuildFilter(request, now, out var filter, out var targetCreatedBy, out var limit))
            return AuditQueryResult.Fail(AuditQueryErrors.InvalidAuditQuery);
        if (!TryDecodeCursor(request.Cursor, out var after))
            return AuditQueryResult.Fail(AuditQueryErrors.InvalidCursor);

        IReadOnlyList<Guid>? targetIds = null;
        if (targetCreatedBy is { } creator)
        {
            targetIds = await ResolveCreatedUsersAsync(creator, ct);
            if (targetIds.Count == 0)
                return AuditQueryResult.Ok(new AuditPage([], null));
        }

        var visibility = AuditVisibility.All;
        if (caller.Role == GlobalRole.Admin)
        {
            var snapshot = await scope.GetScopeAsync(caller.UserId, ct);
            visibility = new AuditVisibility(false, snapshot.SpaceIds.Distinct().ToList(), snapshot.UserIds.Append(caller.UserId).Distinct().ToList());
        }

        var pageSize = Math.Min(limit ?? DefaultLimit, settings.PageMaxSize);
        var rows = await queries.QueryAsync(new AuditQuery(filter, targetIds, visibility, after, pageSize + 1), ct);

        var page = rows.Take(pageSize).ToList();
        var next = rows.Count > pageSize && page.Count > 0 ? EncodeCursor(page[^1]) : null;
        return AuditQueryResult.Ok(new AuditPage(page.Select(ToView).ToList(), next));
    }

    private async Task DenyAsync(CurrentPrincipal caller, string reason, CancellationToken ct)
    {
        var principal = caller.Type switch
        {
            PrincipalType.Device => AuditPrincipal.Device(caller.PrincipalId, caller.UserId),
            PrincipalType.Token => AuditPrincipal.Token(caller.PrincipalId, caller.UserId),
            _ => AuditPrincipal.User(caller.UserId),
        };
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), principal, AuthorizationAuditActions.AccessDenied, AuditOutcome.Denied, null, null,
            new Dictionary<string, string> { ["operation"] = Operation, ["reason"] = reason }, null), ct);
    }

    private async Task<IReadOnlyList<Guid>> ResolveCreatedUsersAsync(Guid creator, CancellationToken ct)
    {
        var ids = new List<Guid>();
        while (ids.Count < ResolveTargetsMax)
        {
            var batch = await identity.ListUsersAsync(new IdentityUserFilter(CreatedByUserId: creator, Skip: ids.Count, Take: ResolveTargetsPageSize), ct);
            ids.AddRange(batch.Select(u => u.Id));
            if (batch.Count < ResolveTargetsPageSize)
                break;
        }

        return ids;
    }

    private bool TryBuildFilter(AuditQueryRequest r, DateTimeOffset now, out AuditFilter filter, out Guid? targetCreatedBy, out int? limit)
    {
        filter = null!;
        targetCreatedBy = null;
        limit = null;

        if (!TryDate(r.From, out var from) || !TryDate(r.To, out var to))
            return false;
        if (from is { } f && to is { } t && f > t)
            return false;
        // A missing "to" means now: the range cap applies to the end that is open, too.
        if (from is { } start && (to ?? now) - start > TimeSpan.FromDays(settings.QueryMaxRangeDays))
            return false;

        if (!TryAction(r.Action, out var action, out var isPrefix))
            return false;
        if (!TryEnum<AuditPrincipalType>(r.PrincipalType, out var principalType) || !TryEnum<AuditOutcome>(r.Outcome, out var outcome))
            return false;
        if (!TryGuid(r.PrincipalId, out var principalId) || !TryGuid(r.NodeId, out var nodeId) || !TryGuid(r.SpaceId, out var spaceId)
            || !TryGuid(r.TargetId, out var targetId) || !TryGuid(r.ApprovalId, out var approvalId) || !TryGuid(r.TargetCreatedBy, out targetCreatedBy))
            return false;

        if (!string.IsNullOrWhiteSpace(r.Limit))
        {
            if (!int.TryParse(r.Limit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1)
                return false;
            limit = parsed;
        }

        filter = new AuditFilter(from, to, action, isPrefix, principalType, principalId, nodeId, spaceId, targetId, outcome, approvalId);
        return true;
    }

    private static bool TryDate(string? text, out DateTimeOffset? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return false;
        value = parsed.ToUniversalTime();
        return true;
    }

    private static bool TryGuid(string? text, out Guid? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!Guid.TryParse(text, out var parsed))
            return false;
        value = parsed;
        return true;
    }

    private static bool TryEnum<TEnum>(string? text, out string? canonical) where TEnum : struct, Enum
    {
        canonical = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        canonical = Enum.GetNames<TEnum>().FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
        return canonical is not null;
    }

    /// <summary>An exact action, or a prefix ending in <c>.*</c> (for example <c>storage.*</c>). Any other asterisk is invalid.</summary>
    private static bool TryAction(string? text, out string? action, out bool isPrefix)
    {
        action = null;
        isPrefix = false;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        text = text.Trim();
        if (text.Length > MaxActionLength)
            return false;
        if (text.EndsWith(".*", StringComparison.Ordinal))
        {
            isPrefix = true;
            action = text[..^1];
        }
        else
            action = text;
        return !action.Contains('*') && action.Length > 0;
    }

    private static string EncodeCursor(AuditEntry last) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{last.At.UtcTicks.ToString(CultureInfo.InvariantCulture)}.{last.Id:N}"));

    private static bool TryDecodeCursor(string? text, out AuditCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        try
        {
            var raw = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text));
            var parts = raw.Split('.');
            if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || !Guid.TryParseExact(parts[1], "N", out var id) || ticks > DateTime.MaxValue.Ticks)
                return false;
            cursor = new AuditCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static AuditEntryView ToView(AuditEntry e) =>
        new(e.Id, e.At, e.LastAt, e.RepeatCount, e.PrincipalType, e.PrincipalId, e.PrincipalUserId, e.Action, e.Outcome, e.NodeId, e.SpaceId,
            e.TargetId, e.SourceAddress, e.DetailsJson);
}

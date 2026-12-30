using System.Collections.Immutable;
using DeviceCloud.Audit.Contracts;

namespace DeviceCloud.Audit.Application;

/// <summary>
/// Adapter of <see cref="IAuditContext"/>: <see cref="AuditLog"/> copies its keys into each record. One instance serves the
/// whole process, and the values flow with the asynchronous call that set them.
/// </summary>
public sealed class AuditContext : IAuditContext
{
    private static readonly string[] Keys =
    [
        AuditContextKeys.Client, AuditContextKeys.McpCallId, AuditContextKeys.ApprovalId, AuditContextKeys.ApprovalOperation,
        AuditContextKeys.RequesterKind, AuditContextKeys.RequesterId,
    ];

    private readonly AsyncLocal<ImmutableDictionary<string, string>?> _current = new();

    public void Set(string key, string value)
    {
        if (!Keys.Contains(key)) throw new ArgumentException($"'{key}' is not a key of the audit context.", nameof(key));
        _current.Value = (_current.Value ?? ImmutableDictionary<string, string>.Empty).SetItem(key, value);
    }

    public void Remove(string key) => _current.Value = _current.Value?.Remove(key);

    /// <summary>The record with the keys of the context added; what the record already says is kept.</summary>
    internal AuditRecord Apply(AuditRecord record)
    {
        if (_current.Value is not { Count: > 0 } values) return record;
        var details = new Dictionary<string, string>(record.Details);
        foreach (var (key, value) in values) details.TryAdd(key, value);
        return record with { Details = details };
    }
}

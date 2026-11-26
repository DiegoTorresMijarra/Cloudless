using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Domain;

namespace DeviceCloud.Audit.Application;

/// <summary>
/// Maps an <see cref="AuditRecord"/> to an <see cref="AuditEntry"/>. <c>Outcome</c>, <c>TargetId</c>,
/// <c>SourceAddress</c> and the on-behalf-of user go into the Details document (local decision, identity.md 3.3):
/// <c>{"outcome":"Failed","targetId":"…","sourceAddress":"…","onBehalfOfUserId":"…","data":{…caller details…}}</c>
/// (absent values are omitted; caller details are nested under <c>data</c> so they cannot collide with these keys).
/// </summary>
public static class AuditEntryMapper
{
    public static AuditEntry ToEntry(AuditRecord record, Guid id)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("outcome", record.Outcome.ToString());
            if (record.TargetId is { } target) json.WriteString("targetId", target);
            if (record.SourceAddress is { Length: > 0 } source) json.WriteString("sourceAddress", source);
            if (record.Principal.OnBehalfOfUserId is { } onBehalf) json.WriteString("onBehalfOfUserId", onBehalf);
            json.WriteStartObject("data");
            foreach (var (key, value) in record.Details.OrderBy(d => d.Key, StringComparer.Ordinal))
                json.WriteString(key, value);
            json.WriteEndObject();
            json.WriteEndObject();
        }

        return new AuditEntry(id, record.At.ToUniversalTime(), record.Principal.Type.ToString(), record.Principal.Id,
            record.Action, record.NodeId, Encoding.UTF8.GetString(stream.ToArray()));
    }
}

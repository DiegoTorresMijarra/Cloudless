using System.Text.Json;

namespace DeviceCloud.Approvals.Domain;

/// <summary>
/// The state of the targets of a request (approvals.md section 1), as the operation describes it. Two fingerprints are
/// equal when their canonical JSON is; the order of arrays counts, so an operation lists its targets in a stable order.
/// </summary>
public sealed record TargetFingerprint
{
    private TargetFingerprint(string json) => Json = json;

    public string Json { get; }

    public static TargetFingerprint From(JsonElement targets) => new(CanonicalJson.Canonicalize(targets));

    /// <summary>From stored JSON: <c>jsonb</c> does not keep the text, so it is canonicalized again.</summary>
    public static TargetFingerprint Parse(string json) => new(CanonicalJson.Canonicalize(json));
}

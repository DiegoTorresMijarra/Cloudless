using System.Text.Json;

namespace DeviceCloud.Approvals.Domain;

public sealed record TargetFingerprint
{
    private TargetFingerprint(string json) => Json = json;

    public string Json { get; }

    public static TargetFingerprint From(JsonElement targets) => new(targets.GetRawText());

    public static TargetFingerprint Parse(string json) => new(json);
}

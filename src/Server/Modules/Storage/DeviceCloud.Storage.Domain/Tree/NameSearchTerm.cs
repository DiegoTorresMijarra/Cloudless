namespace DeviceCloud.Storage.Domain;

/// <summary>A term of a search by name (storage.md 12.3), normalized like <c>Node.NormalizedName</c>.</summary>
public sealed record NameSearchTerm(string Normalized, string ContainsPattern)
{
    public static NameSearchTerm From(string raw) => new(raw, "");
}

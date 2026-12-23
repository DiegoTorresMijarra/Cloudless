namespace DeviceCloud.Storage.Domain;

/// <summary>A term of a search by name (storage.md 12.3), normalized like <c>Node.NormalizedName</c>.</summary>
public sealed record NameSearchTerm(string Normalized, string ContainsPattern)
{
    /// <summary>The LIKE pattern escapes with <c>\</c>, the default of PostgreSQL, so that <c>%</c>, <c>_</c> and <c>\</c> are literal.</summary>
    public static NameSearchTerm From(string raw)
    {
        var normalized = NodeName.Normalize(raw);
        var escaped = normalized.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        return new NameSearchTerm(normalized, $"%{escaped}%");
    }
}

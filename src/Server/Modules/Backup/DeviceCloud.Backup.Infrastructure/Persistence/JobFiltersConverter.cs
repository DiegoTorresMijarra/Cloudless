using System.Text.Json;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>Stores <see cref="JobFilters"/> as a jsonb document through a plain DTO (the domain record has private setters).</summary>
internal sealed class JobFiltersConverter() : ValueConverter<JobFilters, string>(v => ToJson(v), v => FromJson(v))
{
    private sealed record Dto(string[] Include, string[] Exclude, long? MaxFileSizeBytes, bool ExcludeHidden);

    public static string ToJson(JobFilters f) =>
        JsonSerializer.Serialize(new Dto([.. f.Include], [.. f.Exclude], f.MaxFileSizeBytes, f.ExcludeHidden));

    public static JobFilters FromJson(string json)
    {
        var d = JsonSerializer.Deserialize<Dto>(json)!;
        return JobFilters.Create(d.Include, d.Exclude, d.MaxFileSizeBytes, d.ExcludeHidden);
    }
}

internal sealed class JobFiltersComparer() : ValueComparer<JobFilters>((a, b) => object.Equals(a, b), v => v.GetHashCode(), v => v);

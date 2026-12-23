using System.Globalization;
using System.Text.Json;
using System.Xml;

namespace DeviceCloud.Settings.Contracts;

/// <summary>Builds catalog definitions from typed values, so that each module states its ranges once (settings.md 2).</summary>
public static class CatalogDefinitions
{
    public static SettingDefinition Integer(string module, string name, long @default, long min, long max) =>
        Scalar(module, name, SettingKind.Integer, Json(@default), Json(min), Json(max));

    public static SettingDefinition Bytes(string module, string name, long @default, long min, long max) =>
        Scalar(module, name, SettingKind.Bytes, Json(@default), Json(min), Json(max));

    public static SettingDefinition OptionalBytes(string module, string name, long? @default, long min) =>
        new($"{module}:{name}", module, SettingKind.Bytes, @default is { } value ? Json(value) : "null", Json(min), null, Nullable: true, Fields: null);

    public static SettingDefinition Percent(string module, string name, long @default, long min, long max) =>
        Scalar(module, name, SettingKind.Percent, Json(@default), Json(min), Json(max));

    public static SettingDefinition Duration(string module, string name, TimeSpan @default, TimeSpan min, TimeSpan max) =>
        Scalar(module, name, SettingKind.Duration, Json(@default), Json(min), Json(max));

    public static string Json(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Json(TimeSpan value) => JsonSerializer.Serialize(XmlConvert.ToString(value));

    private static SettingDefinition Scalar(string module, string name, SettingKind kind, string @default, string min, string max) =>
        new($"{module}:{name}", module, kind, @default, min, max, Nullable: false, Fields: null);
}

/// <summary>Typed reading of the canonical JSON of a setting.</summary>
public static class SettingsSnapshotReading
{
    public static long GetInt64(this ISettingsSnapshot snapshot, string key) => long.Parse(snapshot.GetJson(key), CultureInfo.InvariantCulture);

    public static int GetInt32(this ISettingsSnapshot snapshot, string key) => checked((int)snapshot.GetInt64(key));

    public static long? GetOptionalInt64(this ISettingsSnapshot snapshot, string key) =>
        snapshot.GetJson(key) is var json && json == "null" ? null : long.Parse(json, CultureInfo.InvariantCulture);

    public static TimeSpan GetDuration(this ISettingsSnapshot snapshot, string key) =>
        XmlConvert.ToTimeSpan(JsonSerializer.Deserialize<string>(snapshot.GetJson(key))!);
}

/// <summary>
/// The typed object a module adapter hands out: the values of the configuration (<typeparamref name="TSource"/>, replaced by
/// <c>IOptionsMonitor</c> on a reload) with the business ones of the snapshot on top. It is rebuilt only when the source object
/// or the snapshot <see cref="ISettingsSnapshot.Revision"/> changes. Without Settings (no database) the configuration is all there is.
/// </summary>
public sealed class BusinessSettingsCache<TSource, TValue>(
    ISettingsReader? reader, Func<TSource, TValue> fromSource, Func<TValue, ISettingsSnapshot, TValue> overlay)
    where TSource : class
    where TValue : class
{
    private sealed record Entry(TSource Source, long Revision, TValue Value);

    private Entry? _entry;

    public TValue Get(TSource source)
    {
        var snapshot = reader?.Current;
        var revision = snapshot?.Revision ?? -1;
        var held = Volatile.Read(ref _entry);
        if (held is not null && ReferenceEquals(held.Source, source) && held.Revision == revision)
            return held.Value;

        var value = fromSource(source);
        if (snapshot is not null)
            value = overlay(value, snapshot);
        Volatile.Write(ref _entry, new Entry(source, revision, value));
        return value;
    }
}

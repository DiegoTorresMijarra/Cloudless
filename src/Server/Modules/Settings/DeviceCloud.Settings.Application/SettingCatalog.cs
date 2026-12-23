using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application;

/// <summary>A catalog entry: the public definition, its domain schema and the canonical default.</summary>
public sealed record CatalogEntry(SettingDefinition Definition, SettingSchema Schema, string DefaultJson)
{
    public string Key => Definition.Key;
}

/// <summary>The settings and rules contributed by every module. Two definitions with the same key are a programming error.</summary>
public sealed class SettingCatalog
{
    private readonly Dictionary<string, CatalogEntry> _byKey = new(StringComparer.Ordinal);

    public SettingCatalog(IEnumerable<ISettingCatalogContribution> contributions, IEnumerable<ISettingRuleContribution> rules)
    {
        var entries = new List<CatalogEntry>();
        foreach (var definition in contributions.SelectMany(c => c.Definitions))
        {
            var schema = Schema(definition);
            if (SettingValue.Validate(schema, definition.DefaultValueJson) is [var error, ..])
                throw new SettingsStartupException($"Setting {definition.Key}: the default value of the catalog is not valid ({error.Rule}).");
            var entry = new CatalogEntry(definition, schema, SettingValue.Canonicalize(schema, definition.DefaultValueJson));
            if (!_byKey.TryAdd(definition.Key, entry))
                throw new SettingsStartupException($"Setting {definition.Key} is declared twice in the catalog.");
            entries.Add(entry);
        }

        Entries = entries;
        Rules = [.. rules];
    }

    public IReadOnlyList<CatalogEntry> Entries { get; }

    public IReadOnlyList<ISettingRuleContribution> Rules { get; }

    public CatalogEntry? Find(string key) => _byKey.GetValueOrDefault(key);

    private static SettingSchema Schema(SettingDefinition definition) => new(
        Type(definition.Kind),
        definition.MinValueJson,
        definition.MaxValueJson,
        definition.Nullable,
        definition.Kind != SettingKind.Composite
            ? null
            : [.. (definition.Fields ?? []).Select(f => new SettingFieldSchema(f.Name, new(Type(f.Kind), f.MinValueJson, f.MaxValueJson, f.Nullable)))]);

    private static SettingValueType Type(SettingKind kind) => kind switch
    {
        SettingKind.Integer => SettingValueType.Integer,
        SettingKind.Bytes => SettingValueType.Bytes,
        SettingKind.Duration => SettingValueType.Duration,
        SettingKind.Boolean => SettingValueType.Boolean,
        SettingKind.Percent => SettingValueType.Percent,
        SettingKind.Composite => SettingValueType.Composite,
        _ => throw new SettingsStartupException($"Unknown setting kind {kind}."),
    };
}

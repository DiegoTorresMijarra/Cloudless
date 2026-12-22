using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Infrastructure;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DeviceCloud.Unit.Tests.Settings;

/// <summary>Issue 0136: the configuration (environment variables) as JSON values of the catalog.</summary>
public sealed class ConfigurationSettingsSourceTests
{
    private static string? Read(SettingDefinition definition, params (string Key, string Value)[] configuration) =>
        new ConfigurationSettingsSource(new ConfigurationBuilder()
            .AddInMemoryCollection(configuration.Select(c => KeyValuePair.Create(c.Key, (string?)c.Value))).Build())
            .GetConfiguredJson(definition);

    private static SettingDefinition Definition(SettingKind kind, bool nullable = false, IReadOnlyList<SettingFieldDefinition>? fields = null) =>
        new("Test:Value", "Test", kind, kind == SettingKind.Composite ? "{\"Days\":7,\"Window\":\"PT1H\"}" : "1", null, null, nullable, fields ?? []);

    [Theory]
    [InlineData(SettingKind.Integer, "20", "20")]
    [InlineData(SettingKind.Integer, "abc", "\"abc\"")]
    [InlineData(SettingKind.Bytes, "1048576", "1048576")]
    [InlineData(SettingKind.Boolean, "TRUE", "true")]
    [InlineData(SettingKind.Duration, "00:15:00", "\"PT15M\"")]
    [InlineData(SettingKind.Duration, "7.00:00:00", "\"P7D\"")]
    [InlineData(SettingKind.Duration, "PT15M", "\"PT15M\"")]
    public void A_scalar_value_becomes_JSON_of_its_kind(SettingKind kind, string configured, string expected) =>
        Assert.Equal(expected, Read(Definition(kind), ("Test:Value", configured)));

    [Fact]
    public void An_absent_key_gives_nothing() => Assert.Null(Read(Definition(SettingKind.Integer), ("Test:Other", "1")));

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    public void An_empty_value_of_a_nullable_setting_is_null(string configured) =>
        Assert.Equal("null", Read(Definition(SettingKind.Integer, nullable: true), ("Test:Value", configured)));

    [Fact]
    public void A_composite_is_read_from_its_child_keys_and_completed_with_the_default()
    {
        var composite = Definition(SettingKind.Composite, fields:
        [
            new SettingFieldDefinition("Days", SettingKind.Integer, null, null, false),
            new SettingFieldDefinition("Window", SettingKind.Duration, null, null, false),
        ]);

        Assert.Equal("{\"Days\":3,\"Window\":\"PT1H\"}", Read(composite, ("Test:Value:Days", "3")));
        Assert.Null(Read(composite));
    }
}

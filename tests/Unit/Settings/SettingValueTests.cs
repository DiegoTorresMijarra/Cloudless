using DeviceCloud.Settings.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Settings;

/// <summary>Issue 0136: a value is validated against its definition (type, range, null, fields of a composite).</summary>
public sealed class SettingValueTests
{
    private static SettingSchema Schema(string kind) => kind switch
    {
        "int" => new(SettingValueType.Integer, "1", "100"),
        "int?" => new(SettingValueType.Integer, "1", "100", Nullable: true),
        "bytes" => new(SettingValueType.Bytes, null, "1048576"),
        "duration" => new(SettingValueType.Duration, "\"PT1M\"", "\"PT1H\""),
        "percent" => new(SettingValueType.Percent),
        "bool" => new(SettingValueType.Boolean),
        _ => new(SettingValueType.Composite, Fields:
        [
            new("Days", new(SettingValueType.Integer, "1", "30")),
            new("Window", new(SettingValueType.Duration, "\"PT1M\"", null, Nullable: true)),
        ]),
    };

    [Theory]
    [InlineData("int", "20", null)]
    [InlineData("int", "1", null)]
    [InlineData("int", "100", null)]
    [InlineData("int", "0", "range")]
    [InlineData("int", "101", "range")]
    [InlineData("int", "1.5", "type")]
    [InlineData("int", "\"3\"", "type")]
    [InlineData("int", "true", "type")]
    [InlineData("int", "not json", "type")]
    [InlineData("int", "null", "nullable")]
    [InlineData("int?", "null", null)]
    [InlineData("bytes", "0", null)]
    [InlineData("bytes", "-1", "range")]
    [InlineData("bytes", "1048577", "range")]
    [InlineData("duration", "\"PT15M\"", null)]
    [InlineData("duration", "\"PT30S\"", "range")]
    [InlineData("duration", "\"PT2H\"", "range")]
    [InlineData("duration", "\"15 minutes\"", "type")]
    [InlineData("duration", "900", "type")]
    [InlineData("percent", "0", null)]
    [InlineData("percent", "100", null)]
    [InlineData("percent", "101", "range")]
    [InlineData("percent", "-1", "range")]
    [InlineData("bool", "true", null)]
    [InlineData("bool", "1", "type")]
    [InlineData("composite", "{\"Days\":7,\"Window\":\"PT5M\"}", null)]
    [InlineData("composite", "{\"Days\":7,\"Window\":null}", null)]
    [InlineData("composite", "{\"Days\":7}", "fields")]
    [InlineData("composite", "{\"Days\":7,\"Window\":null,\"Other\":1}", "fields")]
    [InlineData("composite", "[7]", "type")]
    [InlineData("composite", "{\"Days\":31,\"Window\":null}", "range")]
    public void Validates_type_range_null_and_fields(string kind, string json, string? rule)
    {
        var errors = SettingValue.Validate(Schema(kind), json);

        if (rule is null)
            Assert.Empty(errors);
        else
            Assert.Equal(rule, Assert.Single(errors).Rule);
    }

    [Fact]
    public void An_error_in_a_composite_field_names_the_field()
    {
        var error = Assert.Single(SettingValue.Validate(Schema("composite"), "{\"Days\":0,\"Window\":null}"));

        Assert.Equal("Days", error.Field);
    }

    [Theory]
    [InlineData("duration", "\"PT900S\"", "\"PT15M\"")]
    [InlineData("int", " 20 ", "20")]
    [InlineData("composite", "{\"Window\": \"PT120S\", \"Days\": 7}", "{\"Days\":7,\"Window\":\"PT2M\"}")]
    public void Canonicalizes_a_valid_value(string kind, string json, string expected) =>
        Assert.Equal(expected, SettingValue.Canonicalize(Schema(kind), json));
}

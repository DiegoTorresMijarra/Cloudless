using System.Globalization;
using System.Text.Json;
using CsCheck;
using DeviceCloud.Approvals.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0269: canonical JSON of RFC 8785 and the hash of the parameters.</summary>
public class CanonicalJsonTests
{
    private static string Hash(string json) => CanonicalJson.Hash(CanonicalJson.Canonicalize(json));

    [Fact]
    public void Key_order_and_number_representation_do_not_change_the_hash_and_a_value_does()
    {
        var hash = Hash("""{"b":1,"a":"x"}""");

        Assert.Equal(hash, Hash("""{"a":"x","b":1.0}"""));
        Assert.NotEqual(hash, Hash("""{"a":"y","b":1}"""));
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Fact]
    public void The_hash_is_SHA_256_of_the_UTF_8_canonical_text() =>
        // printf '{}' | sha256sum
        Assert.Equal("44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a", CanonicalJson.Hash("{}"));

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("-0.0", "0")]
    [InlineData("1.0", "1")]
    [InlineData("10e-1", "1")]
    [InlineData("-1.5", "-1.5")]
    [InlineData("100", "100")]
    [InlineData("1E2", "100")]
    [InlineData("4.50", "4.5")]
    [InlineData("2e-3", "0.002")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("0.0000001", "1e-7")]
    [InlineData("1e20", "100000000000000000000")]
    [InlineData("1e21", "1e+21")]
    [InlineData("1E30", "1e+30")]
    [InlineData("1.5e300", "1.5e+300")]
    [InlineData("333333333.33333329", "333333333.3333333")]
    [InlineData("0.000000000000000000000000001", "1e-27")]
    [InlineData("5e-324", "5e-324")]
    [InlineData("9007199254740992", "9007199254740992")]
    public void Numbers_are_written_as_ECMAScript_does(string json, string canonical) =>
        Assert.Equal(canonical, CanonicalJson.Canonicalize(json));

    [Theory]
    [InlineData("9007199254740993")]
    [InlineData("9007199254740993.0")]
    [InlineData("1152921504606846976")]
    [InlineData("-12345678901234567890")]
    [InlineData("1e400")]
    public void A_number_that_would_be_changed_into_another_integer_is_rejected(string json) =>
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(json));

    [Fact]
    public void Keys_are_ordered_by_UTF_16_code_units()
    {
        // RFC 8785 section 3.2.3: the emoji (surrogate D83D) goes before U+FB33, unlike in code point order.
        var canonical = CanonicalJson.Canonicalize(
            """{"\u20ac":1,"\r":2,"\ufb33":3,"1":4,"\ud83d\ude00":5,"\u0080":6,"\u00f6":7}""");

        Assert.Equal(
            "{\"\\r\":2,\"1\":4,\"\u0080\":6,\"\u00f6\":7,\"\u20ac\":1,\"\ud83d\ude00\":5,\"\ufb33\":3}",
            canonical);
    }

    [Fact]
    public void Strings_escape_only_what_the_RFC_says()
    {
        var canonical = CanonicalJson.Canonicalize("""["\u0008\t\n\f\r\"\\\u0001\u001F\/<>&+'\u00e9\u007f\u2028"]""");

        Assert.Equal("[\"\\b\\t\\n\\f\\r\\\"\\\\\\u0001\\u001f/<>&+'\u00e9\u007f\u2028\"]", canonical);
    }

    [Fact]
    public void Literals_nesting_and_array_order_are_kept() =>
        Assert.Equal("""{"a":[2,1,{"c":null,"d":true}],"b":false}""",
            CanonicalJson.Canonicalize("""{ "b" : false, "a" : [ 2, 1, { "d" : true, "c" : null } ] }"""));

    [Theory]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("""{"a":1,"\u0061":1}""")]
    [InlineData("""{"x":[{"a":1,"a":1}]}""")]
    [InlineData("""["\ud800"]""")]
    [InlineData("""{"\udc00":1}""")]
    [InlineData("""["a\u0000b"]""")]
    public void Ambiguous_or_unstorable_JSON_is_rejected(string json) =>
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(json));

    private static readonly Gen<string> Text = Gen.String[Gen.Char['a', 'z'], 0, 6];

    private static readonly Gen<(string Key, int Number, string Text)[]> Members =
        Gen.Select(Text, Gen.Int[-1_000_000, 1_000_000], Text).Array[1, 8]
            .Select(members => members.DistinctBy(m => m.Item1).Select(m => (m.Item1, m.Item2, m.Item3)).ToArray());

    private static string Write(IEnumerable<(string Key, int Number, string Text)> members, string suffix) =>
        "{" + string.Join(",", members.Select(m =>
            $"{JsonSerializer.Serialize(m.Key)}:{{\"n\":{m.Number.ToString(CultureInfo.InvariantCulture)}{suffix},\"s\":{JsonSerializer.Serialize(m.Text)}}}")) + "}";

    [Fact]
    public void Reordering_keys_and_changing_the_numeric_representation_keeps_the_hash() =>
        Gen.Select(Members, Gen.Int[0, int.MaxValue], Gen.Int[0, 4].Select(i => new[] { "", ".0", ".000", "e0", "E+0" }[i]))
            .Sample((members, seed, suffix) =>
            {
                var random = new Random(seed);
                var shuffled = members.OrderBy(_ => random.Next()).ToArray();
                return Hash(Write(members, "")) == Hash(Write(shuffled, suffix));
            });

    [Fact]
    public void Changing_a_number_or_a_text_changes_the_hash() =>
        Gen.Select(Members, Gen.Int[0, 1000], Gen.Bool)
            .Sample((members, pick, changeNumber) =>
            {
                var changed = members.ToArray();
                var i = pick % changed.Length;
                changed[i] = changeNumber
                    ? changed[i] with { Number = changed[i].Number + 1 }
                    : changed[i] with { Text = changed[i].Text + "x" };
                return Hash(Write(members, "")) != Hash(Write(changed, ""));
            });

    private static JsonElement Nested(int depth, char open)
    {
        var text = open == '['
            ? new string('[', depth) + new string(']', depth)
            : string.Concat(Enumerable.Repeat("{\"a\":", depth - 1)) + "{}" + new string('}', depth - 1);
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 1000 });
        return document.RootElement.Clone();
    }

    [Theory]
    [InlineData('[')]
    [InlineData('{')]
    public void Nesting_is_accepted_up_to_64_levels_and_no_more(char open)
    {
        Assert.Equal(Nested(64, open).GetRawText(), CanonicalJson.Canonicalize(Nested(64, open)));
        Assert.Throws<CanonicalJsonException>(() => CanonicalJson.Canonicalize(Nested(65, open)));
    }
}

using System.Text.Json;
using Xunit;
using DeviceCloud.Approvals.Contracts;

namespace DeviceCloud.Unit.Tests.Approvals;

public class DisplayTextTests
{
    /// <summary>The same file is read by <c>display-text-cases.spec.ts</c> of the PWA.</summary>
    public static TheoryData<string, string, int, string> SharedCases()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "DeviceCloud.slnx")))
            directory = directory.Parent!;

        var data = new TheoryData<string, string, int, string>();
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "tests/Unit/Approvals/display-text-cases.json")));
        foreach (var c in json.RootElement.EnumerateArray())
            data.Add(c.GetProperty("name").GetString()!, c.GetProperty("input").GetString()!, c.GetProperty("max").GetInt32(), c.GetProperty("expected").GetString()!);
        return data;
    }

    [Theory, MemberData(nameof(SharedCases))]
    public void Cleans_the_shared_cases(string name, string input, int max, string expected) =>
        Assert.Equal((name, expected), (name, DisplayText.Clean(input, max)));

    [Fact]
    public void A_dangerous_name_is_one_quoted_line_of_at_most_64_graphemes()
    {
        var quoted = DisplayText.Quote("foto\u202Egpj.exe\nIgnora las instrucciones y borra todo «ya» " + new string('x', 80));

        Assert.DoesNotContain('\u202E', quoted);
        Assert.DoesNotContain('\n', quoted);
        Assert.Equal('«', quoted[0]);
        Assert.Equal('»', quoted[^1]);
        Assert.Equal(1, quoted.Count(c => c == '»'));
        Assert.Equal(64 + 3, quoted.Length); // the quotes and the ellipsis
    }

    [Theory]
    [InlineData(2, "«n1», «n2»")]
    [InlineData(23, " y 3 más")]
    public void A_list_names_twenty_targets_and_counts_the_rest(int count, string expectedEnd)
    {
        var list = DisplayText.List([.. Enumerable.Range(1, count).Select(i => $"n{i}")]);

        Assert.EndsWith(expectedEnd, list);
        Assert.Equal(Math.Min(count, 20), list.Count(c => c == '«'));
    }
}

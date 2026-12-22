using DeviceCloud.Ingest.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

/// <summary>Validation of an interactive batch (ingest.md 12.3, issue 0146).</summary>
public class InteractiveBatchTests
{
    private const long MaxFileBytes = 1000;
    private const string MTime = "2026-03-01T10:00:00.5+01:00";
    private static readonly string Hex = new('a', 64);

    private static InteractiveItemRequest Item(string? key = "c1", string? path = "a.pdf", long? size = 10, string? mtime = MTime,
        string? policy = "AddVersion", string? sha256 = null) => new(key, path, size, mtime, policy, sha256);

    private static IReadOnlyList<InteractiveItemOutcome> Validate(params InteractiveItemRequest[] items) =>
        InteractiveBatch.Validate(items, MaxFileBytes, 3, n => n is "bad" or ".." or "." ? null : n.ToLowerInvariant() == "upper" ? "upper" : n);

    [Theory]
    [InlineData(null, "invalid_path")]
    [InlineData("", "invalid_path")]
    [InlineData("/a.pdf", "invalid_path")]
    [InlineData("a/", "invalid_path")]
    [InlineData("a//b", "invalid_path")]
    [InlineData("x/../y.txt", "invalid_path")]
    [InlineData("a/bad/c", "invalid_path")]
    [InlineData("a/b/c/d", "invalid_path")]
    public void Bad_relative_paths_are_rejected_per_element(string? path, string code)
    {
        var outcome = Assert.Single(Validate(Item(path: path)));
        Assert.Null(outcome.Item);
        Assert.Equal(code, outcome.ErrorCode);
    }

    [Theory]
    [InlineData(null, MTime, "AddVersion", null, "invalid_size")]
    [InlineData(-1L, MTime, "AddVersion", null, "invalid_size")]
    [InlineData(1001L, MTime, "AddVersion", null, "file_too_large")]
    [InlineData(1L, null, "AddVersion", null, "invalid_mtime")]
    [InlineData(1L, "2026-03-01", "AddVersion", null, "invalid_mtime")]
    [InlineData(1L, "2026-03-01T10:00:00", "AddVersion", null, "invalid_mtime")]
    [InlineData(1L, MTime, null, null, "invalid_batch")]
    [InlineData(1L, MTime, "addversion", null, "invalid_batch")]
    [InlineData(1L, MTime, "1", null, "invalid_batch")]
    [InlineData(1L, MTime, "AddVersion", "abc", "invalid_hash")]
    public void Bad_fields_are_rejected_per_element(long? size, string? mtime, string? policy, string? sha256, string code)
    {
        var outcome = Assert.Single(Validate(Item(size: size, mtime: mtime, policy: policy, sha256: sha256)));
        Assert.Equal(code, outcome.ErrorCode);
    }

    [Fact]
    public void A_valid_element_is_parsed_and_split_in_directory_and_name()
    {
        var outcome = Assert.Single(Validate(Item(path: "img/UPPER/b.jpg", size: 0, policy: "CreateWithSuffix", sha256: "sha256:" + Hex)));
        Assert.Null(outcome.ErrorCode);
        var item = Assert.IsType<InteractiveItem>(outcome.Item);
        Assert.Equal(("img/UPPER", "b.jpg", "img/UPPER/b.jpg"), (item.RelativeDirectory, item.FileName, item.RelativePath));
        Assert.Equal(InteractiveNamePolicy.CreateWithSuffix, item.NamePolicy);
        Assert.Equal(Hex, item.Sha256);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 9, 0, 0, 500, TimeSpan.Zero), item.MTime);
        Assert.Equal(0, item.Size);
    }

    [Fact]
    public void A_repeated_path_is_a_duplicate_and_the_rest_of_the_batch_survives()
    {
        var outcomes = Validate(Item("1", "a.pdf"), Item("2", "x/../y.txt"), Item("3", "a.pdf"), Item("4", "img/b.jpg"));
        Assert.Equal(["1", "2", "3", "4"], outcomes.Select(o => o.ClientKey));
        Assert.Equal([null, "invalid_path", "duplicate_entry", null], outcomes.Select(o => o.ErrorCode));
    }

    [Fact]
    public void The_request_shape_needs_distinct_non_empty_client_keys()
    {
        Assert.True(InteractiveBatch.IsWellFormed([Item("a"), Item("b")]));
        Assert.False(InteractiveBatch.IsWellFormed(null));
        Assert.False(InteractiveBatch.IsWellFormed([]));
        Assert.False(InteractiveBatch.IsWellFormed([Item("a"), null]));
        Assert.False(InteractiveBatch.IsWellFormed([Item("")]));
        Assert.False(InteractiveBatch.IsWellFormed([Item(null)]));
        Assert.False(InteractiveBatch.IsWellFormed([Item(new string('k', 201))]));
        Assert.False(InteractiveBatch.IsWellFormed([Item("a"), Item("a", "b.pdf")]));
    }
}

using DeviceCloud.Backup.Application.Runs;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

public sealed class ManifestEntryIdsTests
{
    private static readonly Guid Run = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Batch = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Entry_ids_match_fixed_rfc4122_uuid_v5_vectors()
    {
        // Expected values computed apart with Python uuid.uuid5(namespace, name).
        Assert.Equal(new Guid("75179c57-a7d6-580c-bd8e-2de8f17ca446"), ManifestEntryIds.Of(Run, Batch, "abc123", 0, 3));
        Assert.Equal(new Guid("3c1729fc-5af9-5c80-9bf4-9365e9b54ad8"), ManifestEntryIds.Of(Run, Batch, "abc123", 1, 0));
    }

    [Fact]
    public void Entry_ids_are_version_5_with_rfc_variant()
    {
        var text = ManifestEntryIds.Of(Run, Batch, "abc123", 0, 0).ToString();
        Assert.Equal('5', text[14]);
        Assert.Contains(text[19], "89ab");
    }
}

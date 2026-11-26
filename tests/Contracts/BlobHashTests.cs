using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Contract.Tests;

public sealed class BlobHashTests
{
    [Fact]
    public void Default_hash_fails_with_a_clear_message_instead_of_a_null_reference()
    {
        var hash = default(BlobHash);

        Assert.Contains("default(BlobHash)", Assert.Throws<InvalidOperationException>(() => hash.ToObjectKey()).Message);
        Assert.Throws<InvalidOperationException>(() => hash.ToString());
    }
}

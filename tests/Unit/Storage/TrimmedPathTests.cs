using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

public class TrimmedPathTests
{
    [Fact]
    public void It_starts_with_a_slash_and_writes_one_ellipsis_for_each_run_of_hidden_folders()
    {
        Assert.Equal("/Familia/…/Fotos/…", TrimmedPath.Of(["Familia", null, "…", "Fotos", null]));
        Assert.Equal("/…", TrimmedPath.Of([null, null]));
        Assert.Equal("/", TrimmedPath.Of([]));
    }
}

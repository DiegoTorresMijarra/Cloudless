using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface ITrashBinHarness : IAsyncDisposable
{
    ITrashBin Trash { get; }

    LocalPath CreateFile(string name);

    bool Exists(LocalPath path);
}

public abstract class TrashBinContractTests : ContractSuite<ITrashBinHarness>
{
    [Fact]
    public async Task The_file_goes_to_the_trash_or_stays_when_there_is_none()
    {
        var file = Harness.CreateFile("a.txt");

        var result = await Harness.Trash.MoveToTrashAsync(file, Ct);

        Assert.Equal(result == TrashResult.NotAvailable, Harness.Exists(file));
    }
}

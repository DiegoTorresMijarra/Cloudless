using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface ILogFolderHarness : IAsyncDisposable
{
    ILogFolder Open();

    string? Read(string name);

    void DeleteFolder();

    /// <summary>Puts a link in place of a file of the folder, pointing at a file outside it.</summary>
    void PlantLink(string name);

    /// <summary>The content of the file the planted link points at.</summary>
    string Victim();

    /// <summary>Whether only the user (and the administrators of the system) can get to the folder and to the file.</summary>
    bool IsPrivate(string name);
}

public abstract class LogFolderContractTests : ContractSuite<ILogFolderHarness>
{
    private const string Name = "agent-20260101.log";

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void A_folder_that_does_not_exist_is_empty()
    {
        Assert.Empty(Harness.Open().List());
        Harness.Open().Delete(Name);
    }

    [Fact]
    public void Appending_creates_the_file_and_then_adds_to_it()
    {
        Harness.Open().Append(Name, Bytes("one\n"));
        Harness.Open().Append(Name, Bytes("two\n"));

        Assert.Equal("one\ntwo\n", Harness.Read(Name));
        Assert.Equal(new LogFile(Name, 8), Assert.Single(Harness.Open().List()));
    }

    [Fact]
    public void Deleting_removes_only_that_file()
    {
        var folder = Harness.Open();
        folder.Append(Name, Bytes("one"));
        folder.Append("agent-20260102.log", Bytes("two"));

        folder.Delete(Name);
        folder.Delete(Name);

        Assert.Equal("agent-20260102.log", Assert.Single(folder.List()).Name);
    }

    [Fact]
    public void A_folder_deleted_while_in_use_is_created_again()
    {
        var folder = Harness.Open();
        folder.Append(Name, Bytes("one"));

        Harness.DeleteFolder();
        folder.Append(Name, Bytes("two"));

        Assert.Equal("two", Harness.Read(Name));
    }

    [Fact]
    public void A_link_in_place_of_a_file_is_neither_followed_nor_listed()
    {
        var folder = Harness.Open();
        folder.Append("agent-20260102.log", Bytes("x"));
        Harness.PlantLink(Name);

        Assert.ThrowsAny<Exception>(() => folder.Append(Name, Bytes("overwritten")));

        Assert.Equal("untouched", Harness.Victim());
        Assert.Equal("agent-20260102.log", Assert.Single(folder.List()).Name);
    }

    [Fact]
    public void A_new_file_is_private()
    {
        Harness.Open().Append(Name, Bytes("one"));

        Assert.True(Harness.IsPrivate(Name));
    }
}

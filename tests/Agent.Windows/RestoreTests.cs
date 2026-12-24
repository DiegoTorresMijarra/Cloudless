using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Contract.Tests.Agent;
using DeviceCloud.Contract.Tests.Agent.Fakes;

namespace DeviceCloud.Agent.Windows.Tests;

/// <summary>Issue 0213: restores by the engine into a real Windows folder.</summary>
[Trait("Category", WindowsCategory.Name)]
public sealed class RestoreTests : IDisposable
{
    private readonly Sandbox _sandbox = new();
    private readonly FakeRestoreServer _server = new();

    public void Dispose() => _sandbox.Dispose();

    [WindowsFact]
    public async Task Nothing_is_written_through_a_junction_that_is_in_the_destination()
    {
        var destination = _sandbox.Folder("restore");
        var victim = _sandbox.Folder("victim");
        Sandbox.Junction(Path.Combine(destination, "Docs"), victim);
        _server.AddFolder("Docs");
        _server.AddFile("Docs/a.txt", "alpha"u8.ToArray());

        var report = await RestoreAsync(destination);

        var seen = Seen(report, victim);
        Assert.True(Written(victim).Length == 0, seen);
        Assert.True(report.Items.Any(i => i.Reason == RestoreReasons.ReparsePointInPath), seen);
    }

    [WindowsFact]
    public async Task A_folder_swapped_for_a_junction_during_the_restore_does_not_redirect_the_writes()
    {
        var destination = _sandbox.Folder("restore");
        var victim = _sandbox.Folder("victim");
        var docs = Path.Combine(destination, "Docs");
        _server.AddFolder("Docs");
        for (var i = 0; i < 12; i++)
            _server.AddFile($"Docs/f{i:00}.txt", System.Text.Encoding.UTF8.GetBytes($"content {i}"));

        var swap = "the hook never ran";
        var once = 0;
        _server.OnDownload = (_, _) =>
        {
            if (Interlocked.Exchange(ref once, 1) != 0)
                return null;
            try
            {
                Directory.Move(docs, docs + "-aside");
                Sandbox.Junction(docs, victim);
                swap = "swapped";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Refused because the folder is held open: the other outcome the issue allows.
                swap = "refused: " + e.Message;
            }

            return null;
        };

        var report = await RestoreAsync(destination);

        var seen = $"swap: {swap}\n{Seen(report, victim)}";
        Assert.True(once == 1, seen);
        Assert.True(Written(victim).Length == 0, seen);
    }

    [WindowsFact]
    public async Task A_Linux_name_is_written_with_valid_characters_inside_the_destination()
    {
        var destination = _sandbox.Folder("restore");
        _server.AddFile("a:b?.txt", "linux"u8.ToArray());

        var report = await RestoreAsync(destination);

        var expected = Path.Combine(destination, "a_b_.txt");
        var seen = Seen(report, destination);
        Assert.True(Written(destination).SequenceEqual([expected]), seen);
        Assert.Equal("linux", File.ReadAllText(expected));
    }

    private static string[] Written(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories);

    private static string Seen(RestoreReport report, string folder) =>
        $"rejection: {report.Rejection}\nitems: {string.Join("\n  ", report.Items)}\nfiles in {folder}: {string.Join(" | ", Written(folder))}";

    private async Task<RestoreReport> RestoreAsync(string destination)
    {
        await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(_sandbox.Folder("state")), null);
        var engine = new RestoreEngine(_server, Machine.Files(), Machine.Trash(), state, new JobRunGate(), TimeProvider.System);
        // The items of a restore belong to the order that asked for it.
        var command = Guid.NewGuid();
        var now = TimeProvider.System.GetUtcNow();
        await state.AddCommandAsync(
            new LocalCommand(command, LocalCommandKind.Restore, "{}", LocalCommandState.Running, null, null, now, now, Environment.ProcessId));
        return await engine.RunAsync(
            new RestoreRequest(command, Guid.NewGuid(), "", new RestoreTarget.Folder(new LocalPath(destination))),
            CancellationToken.None);
    }
}

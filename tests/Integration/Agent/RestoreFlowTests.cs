using System.Text;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Client;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0204 against the server in process: new folder, overwrite, server trash and a past date.</summary>
public sealed partial class RunPlanningFlowTests
{
    // Escenarios: restaurar en carpeta nueva; overwrite; lo restaurado en su sitio no se vuelve a subir
    [Fact]
    public async Task A_device_restores_what_it_backed_up()
    {
        await using var w = await StartAsync();
        var (_, job) = await w.RunAsync();
        await w.UploadAndCompleteAsync();
        var firstBackup = DateTimeOffset.UtcNow;
        w.Files.AddDirectory(new LocalPath("/home/ana"));

        var fresh = await RestoreAsync(w, job, "Docs", new RestoreTarget.Folder(new LocalPath("/home/ana/restored")));

        Assert.Equal(5, fresh.Items.Count(i => i.State == RestoreItemState.Done));
        Assert.Equal("content 1", Read(w, "/home/ana/restored/f1.txt"));

        // A second version of f1, then the first one back in its place.
        w.Files.WriteFile(new LocalPath($"{Folder}/f1.txt"), Encoding.UTF8.GetBytes("second version"));
        await w.RunAsync();
        await w.UploadAndCompleteAsync();

        var past = await RestoreAsync(w, job, "Docs/f1.txt", new RestoreTarget.InPlace(), at: firstBackup, overwrite: true);

        var item = Assert.Single(past.Items);
        Assert.Equal((RestoreItemState.Done, ReplacedFileLocation.Trash), (item.State, item.Replaced!.Location));
        Assert.Equal("content 1", Read(w, $"{Folder}/f1.txt"));
        var next = await w.RunAsync();
        Assert.Equal(PlanningStatus.ReadyToUpload, next.Result.Status);
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(w.StateFolder), null))
        {
            var run = Assert.Single(await state.GetUnfinishedRunsAsync(Ct));
            Assert.DoesNotContain(await state.GetRunEntriesAsync(run.Id, Ct), e => e.RelativePath == "f1.txt");
        }

        // A file trashed on the server comes back with --include-trash.
        var docs = (await w.ChildrenAsync(job.DeviceRootNodeId))["Docs"];
        var trashed = await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{(await w.ChildrenAsync(docs))["f0.txt"]}", null, w.Pwa);
        Assert.True(trashed.IsSuccessStatusCode);

        var without = await RestoreAsync(w, job, "Docs", new RestoreTarget.Folder(new LocalPath("/home/ana/live")));
        var with = await RestoreAsync(w, job, "Docs", new RestoreTarget.Folder(new LocalPath("/home/ana/trash")), includeTrash: true);

        Assert.Null(Read(w, "/home/ana/live/f0.txt"));
        Assert.Equal("content 0", Read(w, "/home/ana/trash/f0.txt"));
        Assert.Equal((4, 5), (without.Items.Count, with.Items.Count));
    }

    private static string? Read(World w, string path) =>
        w.Files.ReadFile(new LocalPath(path)) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private static async Task<RestoreReport> RestoreAsync(
        World w, AgentJob job, string path, RestoreTarget target,
        DateTimeOffset? at = null, bool overwrite = false, bool includeTrash = false)
    {
        await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(w.StateFolder), null);
        await state.ReplaceJobCopiesAsync(
            [new JobCopy(job.Id, job.Revision, job.Enabled, JsonSerializer.Serialize(job, ProtocolJson.Options), DateTimeOffset.UtcNow)],
            null, Ct);
        var command = Guid.NewGuid();
        await state.AddCommandAsync(
            new LocalCommand(command, LocalCommandKind.Restore, "{}", LocalCommandState.Running, null, null,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Environment.ProcessId), Ct);
        var engine = new RestoreEngine(
            new RestoreClient(w.Channel), w.Files, new InMemoryTrashBin(w.Files), state, new JobRunGate(), TimeProvider.System);

        var report = await engine.RunAsync(
            new RestoreRequest(command, job.DeviceRootNodeId, path, target)
            {
                At = at?.UtcDateTime.ToString("O"), Overwrite = overwrite, IncludeTrash = includeTrash,
            }, Ct);

        Assert.Null(report.Rejection);
        Assert.NotEmpty(report.Items);
        return report;
    }
}

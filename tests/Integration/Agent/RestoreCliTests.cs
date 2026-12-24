using System.Text.RegularExpressions;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;
using Microsoft.AspNetCore.Http;
using System.Text.Json;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0205: the <c>restore</c> order against the server in process.</summary>
public sealed partial class BackgroundAgentTests
{
    private const string Summary = "Restaurados: ";

    /// <summary>Sends to the server trash the file of that name, walking down from the roots of the Spaces.</summary>
    private static async Task TrashAsync(Cloud cloud, string name)
    {
        var spaces = await JsonAsync(await SendAsync(cloud.Host, HttpMethod.Get, "/api/spaces", null, cloud.Pwa));
        var folders = new Queue<Guid>(Items(spaces).Select(s => s.GetProperty("rootNodeId").GetGuid()));
        while (folders.TryDequeue(out var folder))
        {
            var children = await JsonAsync(await SendAsync(cloud.Host, HttpMethod.Get, $"/api/nodes/{folder}/children", null, cloud.Pwa));
            foreach (var child in Items(children))
            {
                var id = child.GetProperty("id").GetGuid();
                if (child.GetProperty("name").GetString() == name)
                {
                    var trashed = await SendAsync(cloud.Host, HttpMethod.Delete, $"/api/nodes/{id}", null, cloud.Pwa);
                    Assert.True(trashed.IsSuccessStatusCode, trashed.StatusCode.ToString());
                    return;
                }

                folders.Enqueue(id);
            }
        }

        Assert.Fail($"{name} is not on the server");

        static IEnumerable<JsonElement> Items(JsonElement body) =>
            (body.ValueKind == JsonValueKind.Array ? body : body.GetProperty("items")).EnumerateArray();
    }

    private static async Task<int> BackUpAsync(Cloud cloud)
    {
        var cli = new Cli(cloud.Device);
        var exit = await cli.RunAsync("run-now", "--wait");
        Assert.True(exit == CliExit.Ok, cli.All);
        return exit;
    }

    private static async Task LinkWithDocsAsync(Cloud cloud)
    {
        var link = new Cli(cloud.Device, typed: await cloud.CodeAsync());
        Assert.True(await link.RunAsync("link", cloud.Front.Url.ToString()) == CliExit.Ok, link.All);
        await cloud.AddJobAsync((await CredentialAsync(cloud.Device))!.DeviceId, "Docs");
    }

    private static async Task<(int Exit, Cli Cli)> RestoreAsync(Device device, params string[] args)
    {
        var cli = new Cli(device);
        return (await cli.RunAsync(["restore", .. args]), cli);
    }

    private static string Source(Cloud cloud, string name) => Path.Combine(cloud.Device.Source, name);

    private static List<string> Ids(string listing) =>
        [.. Regex.Matches(listing, "^[0-9a-f-]{36}", RegexOptions.Multiline).Select(m => m.Value)];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_lists_the_Versions_and_brings_back_the_first_one(bool background)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        foreach (var content in (string[])["one", "second", "the third"])
        {
            await File.WriteAllTextAsync(Source(cloud, "informe.pdf"), content, Ct);
            await BackUpAsync(cloud);
        }

        await using var agent = background ? await Running.StartAsync(cloud.Device) : null;

        var (listed, list) = await RestoreAsync(cloud.Device, "Docs/informe.pdf", "--list");

        Assert.True(listed == CliExit.Ok, list.All);
        var ids = Ids(list.Out.ToString());
        Assert.Equal(3, ids.Count);
        Assert.Contains("actual", list.Out.ToString().Split('\n').Single(l => l.StartsWith(ids[0], StringComparison.Ordinal)));

        var (exit, cli) = await RestoreAsync(cloud.Device, "Docs/informe.pdf", "--version", ids[^1], "--to", "r");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(cloud.Device.Home, "r", "informe.pdf"), Ct));
        Assert.Contains($"{Summary}1", cli.Out.ToString());

        var (again, second) = await RestoreAsync(cloud.Device, "Docs/informe.pdf", "--version", ids[^1], "--to", "r");
        Assert.True(again == CliExit.Ok, second.All);
        Assert.Contains("Ya iguales: 1", second.Out.ToString());

        var (folder, wrong) = await RestoreAsync(cloud.Device, "Docs", "--version", ids[^1], "--to", "w");
        Assert.True(folder == CliExit.Usage, wrong.All);
        Assert.Contains("fichero", wrong.Error.ToString());
    }

    [Fact]
    public async Task At_brings_what_there_was_then_into_a_new_folder_of_the_current_one()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        await Task.Delay(50, Ct);
        var then = DateTimeOffset.UtcNow;
        await Task.Delay(50, Ct);
        await File.WriteAllTextAsync(Source(cloud, "a.txt"), "changed", Ct);
        await File.WriteAllTextAsync(Source(cloud, "later.txt"), "later", Ct);
        await BackUpAsync(cloud);

        var (exit, cli) = await RestoreAsync(cloud.Device, "Docs", "--at", then.UtcDateTime.ToString("O"));

        Assert.True(exit == CliExit.Ok, cli.All);
        var folder = Assert.Single(Directory.GetDirectories(cloud.Device.Home, "DeviceCloud-Restore-*"));
        Assert.Matches(@"DeviceCloud-Restore-\d{8}-\d{6}$", folder);
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(folder, "a.txt"), Ct));
        Assert.False(File.Exists(Path.Combine(folder, "later.txt")));
    }

    [Fact]
    public async Task What_is_in_the_server_trash_is_marked_and_restored_only_with_include_trash()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        for (var i = 0; i < 8; i++)
            await File.WriteAllTextAsync(Source(cloud, $"f{i}.txt"), $"content {i}", Ct);
        await File.WriteAllTextAsync(Source(cloud, "viejo.txt"), "old content", Ct);
        await BackUpAsync(cloud);
        // Trashed on the server: the agent only propagates deletions where the disk has a volume id, which not every
        // machine that runs these tests gives.
        await TrashAsync(cloud, "viejo.txt");

        var (_, plain) = await RestoreAsync(cloud.Device, "Docs", "--list");
        Assert.DoesNotContain("viejo.txt", plain.Out.ToString());
        var (listed, list) = await RestoreAsync(cloud.Device, "Docs", "--list", "--include-trash");

        Assert.True(listed == CliExit.Ok, list.All);
        Assert.Contains("papelera", list.Out.ToString().Split('\n').Single(l => l.Contains("viejo.txt", StringComparison.Ordinal)));

        var (missing, without) = await RestoreAsync(cloud.Device, "Docs/viejo.txt", "--to", "r");
        Assert.True(missing == CliExit.Server, without.All);

        var (exit, cli) = await RestoreAsync(cloud.Device, "Docs/viejo.txt", "--include-trash", "--to", "r");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Equal("old content", await File.ReadAllTextAsync(Path.Combine(cloud.Device.Home, "r", "viejo.txt"), Ct));
        var (_, still) = await RestoreAsync(cloud.Device, "Docs", "--list", "--include-trash");
        Assert.Contains("papelera", still.Out.ToString());
    }

    [Fact]
    public async Task Several_roots_need_root_and_what_is_not_there_is_not_found()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await cloud.AddJobAsync((await CredentialAsync(cloud.Device))!.DeviceId, "Otros", spaceName: "Archivo");
        await BackUpAsync(cloud);

        var (several, cli) = await RestoreAsync(cloud.Device, "Docs", "--to", "r");

        Assert.True(several == CliExit.Usage, cli.All);
        Assert.Contains("--root", cli.Error.ToString());
        Assert.Contains("Docs", cli.Error.ToString());
        Assert.Contains("Archivo", cli.Error.ToString());
        Assert.False(Directory.Exists(Path.Combine(cloud.Device.Home, "r")));

        var (unknown, notFound) = await RestoreAsync(cloud.Device, "Otros", "--root", "Docs", "--to", "r");

        Assert.True(unknown == CliExit.Server, notFound.All);
        Assert.Contains("No se ha encontrado", notFound.Error.ToString());
        Assert.DoesNotContain("Archivo", notFound.All);

        var (exit, ok) = await RestoreAsync(cloud.Device, "Otros", "--root", "Archivo", "--to", "r");
        Assert.True(exit == CliExit.Ok, ok.All);
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(cloud.Device.Home, "r", "a.txt"), Ct));
    }

    [Fact]
    public async Task Nothing_is_overwritten_without_overwrite_and_a_dry_run_writes_nothing()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        var there = Path.Combine(cloud.Device.Home, "r", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        await File.WriteAllTextAsync(there, "mine", Ct);

        var (dry, preview) = await RestoreAsync(cloud.Device, "Docs", "--to", "r", "--overwrite", "--dry-run");

        Assert.True(dry == CliExit.Ok, preview.All);
        Assert.Contains($"se sobrescribiría: {there}", preview.Out.ToString());
        Assert.Equal("mine", await File.ReadAllTextAsync(there, Ct));

        var (exit, cli) = await RestoreAsync(cloud.Device, "Docs", "--to", "r");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Contains("Saltados: 1", cli.Out.ToString());
        Assert.Equal("mine", await File.ReadAllTextAsync(there, Ct));
    }

    [Fact]
    public async Task A_folder_that_others_can_write_is_refused_with_the_reason()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        var shared = Directory.CreateDirectory(Path.Combine(cloud.Device.Home, "shared")).FullName;
        File.SetUnixFileMode(shared, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);

        var (exit, cli) = await RestoreAsync(cloud.Device, "Docs", "--to", "shared");

        Assert.True(exit == CliExit.Usage, cli.All);
        Assert.Contains("otros usuarios", cli.Error.ToString());
        Assert.Contains("destination_writable_by_others", cli.Error.ToString());
        Assert.Empty(Directory.GetFileSystemEntries(shared));
    }

    [Fact]
    public async Task A_restore_left_running_by_a_process_that_stopped_is_finished_by_the_next_one()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        var id = Guid.NewGuid();
        var target = Path.Combine(cloud.Device.Home, "resumed");
        await using var state = await cloud.Device.ClientStateAsync();
        var args = new { path = "Docs", folder = target };
        await state.AddCommandAsync(new LocalCommand(id, LocalCommandKind.Restore,
            JsonSerializer.Serialize(args, ProtocolJson.Options), LocalCommandState.Running, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1), Ct);

        await using var agent = await Running.StartAsync(cloud.Device);

        await UntilStateAsync(agent.State, id, LocalCommandState.Succeeded);
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(target, "a.txt"), Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ctrl_C_cancels_the_restore_and_leaves_no_partial_file(bool background)
    {
        var holding = false;
        var held = new TaskCompletionSource();
        await using var cloud = await Cloud.StartAsync(fixture, answered: async context =>
        {
            if (!Volatile.Read(ref holding) || context.Request.Method != "GET"
                || !context.Request.Path.Value!.Contains("/restore/content/", StringComparison.Ordinal))
            {
                return false;
            }

            held.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
            return true;
        });
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        await using var agent = background ? await Running.StartAsync(cloud.Device) : null;
        Volatile.Write(ref holding, true);
        using var interrupt = new CancellationTokenSource();
        var cli = new Cli(cloud.Device);

        var running = cli.RunAsync(interrupt.Token, "restore", "Docs", "--to", "r");
        await held.Task.WaitAsync(Patience, Ct);
        await interrupt.CancelAsync();
        var exit = await running;

        Assert.True(exit == CliExit.Interrupted, cli.All);
        Assert.Contains("--to", cli.Error.ToString());
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(cloud.Device.Home, "r")));
    }

    [Fact]
    public async Task Stopping_the_foreground_agent_ends_the_restore_instead_of_waiting_for_ever()
    {
        var holding = false;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var cloud = await Cloud.StartAsync(fixture, answered: async context =>
        {
            if (!Volatile.Read(ref holding) || !context.Request.Path.Value!.Contains("/restore/content/", StringComparison.Ordinal))
                return false;
            held.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
            return true;
        });
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        Volatile.Write(ref holding, true);
        var cli = ShortStop(cloud.Device);
        using var giveUp = new CancellationTokenSource();
        var running = cli.RunUntilAsync(giveUp.Token, "restore", "Docs", "--to", "r");
        await held.Task.WaitAsync(Patience, Ct);

        var stop = new Cli(cloud.Device);
        Assert.True(await stop.RunAsync("stop") == CliExit.Ok, stop.All);

        Assert.Equal(CliExit.Server, await EndedAsync(running, cli));
        Assert.Contains("se ha detenido antes de terminar", cli.Error.ToString());
        Assert.Contains("--to", cli.Error.ToString());
        await using var state = await cloud.Device.ClientStateAsync();
        Assert.Single(await state.GetCommandsAsync(LocalCommandState.Cancelled, Ct), c => c.Kind == LocalCommandKind.Restore);
    }

    [Fact]
    public async Task An_old_note_about_the_protocol_does_not_stop_a_restore_in_the_foreground()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        await using (var state = await cloud.Device.ClientStateAsync())
        {
            await state.SaveStatusNoteAsync(new StatusNote("protocolUnsupported", StatusSeverity.Error,
                """{"minimum":7,"current":9}""", DateTimeOffset.UtcNow.AddDays(-1)), Ct);
        }

        var (exit, cli) = await RestoreAsync(cloud.Device, "Docs", "--to", "r");

        Assert.True(exit == CliExit.Ok, cli.All);
    }

    [Fact]
    public async Task A_restore_in_the_foreground_without_server_exits_with_2_and_leaves_nothing_queued()
    {
        using var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh", Guid.NewGuid());
        var cli = new Cli(device);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var exit = await cli.RunUntilAsync(stop.Token, "restore", "Docs", "--to", "r");

        Assert.True(exit == CliExit.Server, $"exit {exit}: {cli.All}");
        Assert.Contains("No se puede conectar", cli.Error.ToString());
        await using var state = await device.ClientStateAsync();
        Assert.Empty(await state.GetCommandsAsync(LocalCommandState.Queued, Ct));
    }

    [Fact]
    public async Task What_a_dead_command_line_left_is_dropped_if_only_read_and_finished_if_it_restores()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        var folder = Path.Combine(cloud.Device.Home, "orphan");
        await using var state = await cloud.Device.TryClientStateAsync() ?? throw new InvalidOperationException("No state.");
        var list = await OrphanAsync(state, new RestoreArgs("Docs", List: true));
        var dryRun = await OrphanAsync(state, new RestoreArgs("Docs", Folder: folder, DryRun: true));
        var real = await OrphanAsync(state, new RestoreArgs("Docs", Folder: folder));
        // Its output cannot be written: the order ends as failed, it is not run again and again.
        var unwritable = await OrphanAsync(state, new RestoreArgs("Docs", Folder: folder + "-2"));
        Directory.CreateDirectory(RestoreFiles.Output(cloud.Device.Paths.State, unwritable) + ".tmp");

        await using var agent = await Running.StartAsync(cloud.Device);
        await UntilAsync(
            async () => (await state.GetCommandAsync(unwritable, Ct))!.State is LocalCommandState.Failed or LocalCommandState.Succeeded,
            "the restore whose output cannot be written");

        Assert.Equal(LocalCommandState.Cancelled, (await state.GetCommandAsync(list, Ct))!.State);
        Assert.Equal(LocalCommandState.Cancelled, (await state.GetCommandAsync(dryRun, Ct))!.State);
        Assert.Equal(LocalCommandState.Succeeded, (await state.GetCommandAsync(real, Ct))!.State);
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(folder, "a.txt"), Ct));
        Assert.Equal(LocalCommandState.Failed, (await state.GetCommandAsync(unwritable, Ct))!.State);
    }

    private static async Task<Guid> OrphanAsync(IAgentStateStore state, RestoreArgs args)
    {
        var now = DateTimeOffset.UtcNow;
        var command = new LocalCommand(
            Guid.CreateVersion7(), LocalCommandKind.Restore, JsonSerializer.Serialize(args, ProtocolJson.Options),
            LocalCommandState.Queued, null, null, now, now, int.MaxValue);
        await state.AddCommandAsync(command, Ct);
        return command.Id;
    }
}

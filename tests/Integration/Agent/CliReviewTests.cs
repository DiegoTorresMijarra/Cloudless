using System.Diagnostics;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Findings of the final review of the command line and the background process.</summary>
public sealed partial class BackgroundAgentTests
{
    private static string StateFile(Device device, string name) => Path.Combine(device.Paths.State.Value, name);

    private static string ConfigFile(Device device, string name) => Path.Combine(device.Paths.Config.Value, name);

    private static Task<Front> HoldingAsync(Cloud cloud, Func<PathString, bool> held, TaskCompletionSource reached) =>
        Front.StartAsync(cloud.Host, async context =>
        {
            if (!held(context.Request.Path))
                return false;
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
            return false;
        });

    [Fact]
    public async Task A_background_process_that_cannot_start_ends_with_a_failure_and_says_why()
    {
        using var device = new Device();
        await (await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct)).DisposeAsync();
        await using (var database = new SqliteConnection($"Data Source={StateFile(device, "state.db")};Pooling=False"))
        {
            await database.OpenAsync(Ct);
            await using var command = database.CreateCommand();
            command.CommandText = "INSERT INTO SchemaVersion(Version, AppliedAt) VALUES (999, '2026-01-01')";
            await command.ExecuteNonQueryAsync(Ct);
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])[AgentDll(), "run", "--background", "--allow-privileged"])
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in device.Variables)
            start.Environment[key] = value;
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(Ct);
            var error = process.StandardError.ReadToEndAsync(Ct);
            await process.WaitForExitAsync(Ct).WaitAsync(Patience, Ct);
            var said = await output + await error;

            Assert.True(process.ExitCode != 0, $"exit {process.ExitCode}: {said}");
            Assert.Contains("state", said, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }

    [Fact]
    public async Task A_restore_that_waits_does_not_take_over_from_an_agent_that_was_stopped()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var front = await HoldingAsync(
            cloud, p => p.StartsWithSegments("/api/backup/device/restore/content"), downloading);
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Docs");
        await BackUpAsync(cloud);
        await using var agent = await Running.StartAsync(cloud.Device);
        var cli = new Cli(cloud.Device);
        using var giveUp = new CancellationTokenSource();
        var running = cli.RunUntilAsync(giveUp.Token, "restore", "Docs", "--to", "r");
        await Task.WhenAny(downloading.Task, running);
        Assert.False(running.IsCompleted, cli.All);

        var stop = new Cli(cloud.Device);
        Assert.True(await stop.RunAsync("stop") == CliExit.Ok, stop.All);

        try
        {
            Assert.Equal(CliExit.Server, await EndedAsync(running, cli));
            Assert.Contains("se ha detenido antes de terminar", cli.Error.ToString());
            var again = new Cli(cloud.Device);
            await again.RunAsync("stop");
            Assert.Contains("no está en marcha", again.All);
        }
        finally
        {
            await giveUp.CancelAsync();
        }
    }

    [Theory]
    [InlineData("restore")]
    [InlineData("run-now")]
    public async Task Unlink_while_a_command_waits_for_the_background_process_ends_it_and_purges_everything(string order)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = false;
        await using var front = await HoldingAsync(
            cloud,
            p => armed && p.StartsWithSegments(order == "restore" ? "/api/backup/device/restore/content" : "/uploads")
                || armed && order == "run-now" && p.StartsWithSegments("/api/uploads"),
            reached);
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Docs");
        await BackUpAsync(cloud);
        AddFiles(cloud.Device, 3);
        armed = true;
        await using var agent = await Running.StartAsync(cloud.Device);
        var cli = new Cli(cloud.Device);
        using var giveUp = new CancellationTokenSource();
        var running = cli.RunUntilAsync(
            giveUp.Token, order == "restore" ? ["restore", "Docs", "--to", "r"] : ["run-now", "--wait"]);
        await Task.WhenAny(reached.Task, running);
        Assert.False(running.IsCompleted, cli.All);
        await agent.State.DisposeAsync();

        var (unlink, exit) = await UnlinkAsync(cloud.Device);

        try
        {
            Assert.True(exit == CliExit.Ok, unlink.All);
            Assert.Equal(CliExit.Relink, await EndedAsync(running, cli));
            Assert.Contains("desvinculado", cli.Error.ToString());
            Assert.DoesNotContain("seguirá", cli.All);
            Assert.False(File.Exists(StateFile(cloud.Device, "state.db")));
        }
        finally
        {
            await giveUp.CancelAsync();
        }
    }

    [Fact]
    public async Task Unlink_deletes_the_damaged_copy_that_the_database_really_keeps()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkedAsync(cloud);
        await File.WriteAllTextAsync(StateFile(cloud.Device, "state.db"), new string('x', 8192), Ct);
        await (await SqliteAgentStateStore.OpenOwnerAsync(cloud.Device.Paths.State, null, Ct)).DisposeAsync();
        var copy = Assert.Single(Directory.GetFiles(cloud.Device.Paths.State.Value, "state.db.corrupt-*"));

        var (cli, exit) = await UnlinkAsync(cloud.Device, "--local-only");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.False(File.Exists(copy), copy);
    }

    [Theory]
    [InlineData("unlink")]
    [InlineData("run-now")]
    [InlineData("restore", "Docs", "--to", "r")]
    public async Task A_damaged_credential_is_explained_and_asks_to_relink(params string[] args)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkedAsync(cloud);
        await File.WriteAllTextAsync(ConfigFile(cloud.Device, "credential.json"), "{garbage", Ct);
        var cli = new Cli(cloud.Device);

        var exit = await cli.RunAsync(args);

        Assert.True(exit == CliExit.Relink, $"exit {exit}: {cli.All}");
        Assert.Contains("unlink --local-only", cli.Error.ToString());
    }

    [Fact]
    public async Task A_damaged_credential_can_be_removed_or_replaced()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkedAsync(cloud);
        var credential = ConfigFile(cloud.Device, "credential.json");
        await File.WriteAllTextAsync(credential, "{garbage", Ct);
        await LinkedAsync(cloud);
        await File.WriteAllTextAsync(credential, "{garbage", Ct);

        var (cli, exit) = await UnlinkAsync(cloud.Device, "--local-only");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.False(File.Exists(credential));
    }

    [Fact]
    public async Task An_unforeseen_error_is_a_message_and_an_exit_code()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkedAsync(cloud);
        var cli = new Cli(cloud.Device);
        cli.Context = cli.Context with { OpenClientState = _ => throw new NotSupportedException("boom") };
        var exit = -1;

        var escaped = await Record.ExceptionAsync(async () => exit = await cli.RunAsync("run-now"));

        Assert.Null(escaped);
        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains("Error inesperado", cli.Error.ToString());
        Assert.DoesNotContain("   at ", cli.All);
    }

    [Fact]
    public async Task Linking_with_the_background_process_running_keeps_name_platform_and_date()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await using var agent = await Running.StartAsync(cloud.Device);

        await LinkedAsync(cloud);

        foreach (var key in (string[])[AgentConfigKeys.DeviceName, AgentConfigKeys.Platform, AgentConfigKeys.LinkedAt])
            Assert.False(string.IsNullOrEmpty(await agent.State.GetConfigAsync(key, Ct)), key);
    }

    [Fact]
    public async Task A_link_that_cannot_read_the_Jobs_ends_after_the_poll_limit_as_linked()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var front = await HoldingAsync(
            cloud, p => p.Value!.EndsWith("/jobs", StringComparison.Ordinal), asked);
        var cli = new Cli(cloud.Device, typed: await cloud.CodeAsync());
        using var giveUp = new CancellationTokenSource();
        var running = cli.RunUntilAsync(giveUp.Token, "link", front.Url.ToString());

        await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(45), Ct));

        try
        {
            Assert.True(running.IsCompleted, "it keeps waiting: " + cli.All);
            Assert.True(await running == CliExit.Ok, cli.All);
            Assert.Contains("Equipo vinculado", cli.Out.ToString());
        }
        finally
        {
            await giveUp.CancelAsync();
        }
    }

    [Theory]
    [InlineData(401, "invalid_token", CliExit.Relink, "vincul")]
    [InlineData(426, "protocol_unsupported", CliExit.ProtocolUnsupported, "actualiza")]
    public async Task A_restore_that_the_server_refuses_for_the_Device_has_its_exit_code(
        int status, string code, int expected, string text)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var refuse = false;
        await using var front = await Front.StartAsync(cloud.Host, async context =>
        {
            if (!refuse || !context.Request.Path.StartsWithSegments("/api/backup/device/restore"))
                return false;
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/problem+json";
            await context.Response.WriteAsync($$"""{"status":{{status}},"code":"{{code}}"}""");
            return true;
        });
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Docs");
        await BackUpAsync(cloud);
        refuse = true;

        var (exit, cli) = await RestoreAsync(cloud.Device, "Docs", "--to", "r");

        Assert.True(exit == expected, $"exit {exit}: {cli.All}");
        Assert.Contains(text, cli.Error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Run_now_takes_the_identifier_of_the_Job()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        await using var state = await cloud.Device.ClientStateAsync();
        var job = (await state.GetJobCopiesAsync(Ct))[0].JobId;
        var cli = new Cli(cloud.Device);

        var exit = await cli.RunAsync("run-now", job.ToString(), "--wait");

        Assert.True(exit == CliExit.Ok, cli.All);
    }

    [Fact]
    public async Task A_rejected_copy_does_not_show_the_issues_of_an_earlier_one_and_speaks_Spanish()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var reject = false;
        await using var front = await Front.StartAsync(cloud.Host, async context =>
        {
            if (!reject || context.Request.Method != "POST" || !context.Request.Path.Value!.EndsWith("/runs", StringComparison.Ordinal))
                return false;
            context.Response.StatusCode = 409;
            context.Response.ContentType = "application/problem+json";
            await context.Response.WriteAsync("""{"status":409,"code":"job_disabled"}""");
            return true;
        });
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Docs");
        await BackUpAsync(cloud);
        await using (var state = await cloud.Device.ClientStateAsync())
        {
            var job = (await state.GetJobCopiesAsync(Ct))[0].JobId;
            var earlier = (await state.GetLatestRunAsync(job, Ct))!;
            await state.AddRunIssuesAsync([new LocalRunIssue(earlier.Id, 999, "photos", "earlier.txt", "unreadable")], Ct);
        }

        reject = true;
        AddFiles(cloud.Device, 1);
        var cli = new Cli(cloud.Device);

        var exit = await cli.RunAsync("run-now", "--wait");

        Assert.True(exit == CliExit.Server, $"exit {exit}: {cli.All}");
        Assert.DoesNotContain("earlier.txt", cli.All);
        Assert.DoesNotContain("rejected", cli.All, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Linking_again_forgets_a_pending_unlink()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        Directory.CreateDirectory(cloud.Device.Paths.Config.Value);
        await File.WriteAllTextAsync(ConfigFile(cloud.Device, "unlink.pending"), "", Ct);

        await LinkedAsync(cloud);

        Assert.False(File.Exists(ConfigFile(cloud.Device, "unlink.pending")));
    }

    [Fact]
    public async Task Linking_as_another_Device_cancels_the_orders_of_the_previous_one()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkedAsync(cloud);
        await using var state = await cloud.Device.ClientStateAsync();
        var now = DateTimeOffset.UtcNow;
        foreach (var kind in (LocalCommandKind[])[LocalCommandKind.RunNow, LocalCommandKind.Restore])
            await state.AddCommandAsync(
                new LocalCommand(Guid.CreateVersion7(), kind, "{}", LocalCommandState.Queued, null, null, now, now, 1), Ct);

        await LinkedAsync(cloud);

        Assert.Equal(2, (await state.GetCommandsAsync(LocalCommandState.Cancelled, Ct)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_now_on_a_Device_without_Jobs_ends_and_says_so(bool background)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkedAsync(cloud);
        await using var agent = background ? await Running.StartAsync(cloud.Device) : null;
        var cli = new Cli(cloud.Device);
        using var giveUp = new CancellationTokenSource();
        var running = cli.RunUntilAsync(giveUp.Token, "run-now", "--wait");

        try
        {
            Assert.Equal(CliExit.Server, await EndedAsync(running, cli));
            Assert.Contains("Este equipo no tiene ningún Job", cli.Error.ToString());
        }
        finally
        {
            await giveUp.CancelAsync();
        }
    }
}

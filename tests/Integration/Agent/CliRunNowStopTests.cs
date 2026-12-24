using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.State;
using Microsoft.AspNetCore.Http;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0203: a waited copy whose agent stops before the copy has ended.</summary>
public sealed partial class BackgroundAgentTests
{
    private static Task<Front> HoldingUploadsAsync(Cloud cloud, TaskCompletionSource uploading) =>
        Front.StartAsync(cloud.Host, async context =>
        {
            if (!context.Request.Path.StartsWithSegments("/uploads") && !context.Request.Path.StartsWithSegments("/api/uploads"))
                return false;
            uploading.TrySetResult();
            // Held until the agent cuts the request.
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
            return false;
        });

    private static async Task<int> EndedAsync(Task<int> running, Cli cli)
    {
        await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(30), Ct));
        Assert.True(running.IsCompleted, "it keeps waiting: " + cli.All);
        return await running;
    }

    private static Cli ShortStop(Device device)
    {
        var cli = new Cli(device);
        cli.Context = cli.Context with { Options = cli.Context.Options with { StopTimeout = TimeSpan.FromMilliseconds(500) } };
        return cli;
    }

    [Fact]
    public async Task Stopping_the_foreground_agent_ends_run_now_and_cancels_the_copy()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var uploading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var front = await HoldingUploadsAsync(cloud, uploading);
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Fotos");
        AddFiles(cloud.Device, 3);
        var cli = ShortStop(cloud.Device);
        using var giveUp = new CancellationTokenSource();
        var running = cli.RunUntilAsync(giveUp.Token, "run-now");
        await Task.WhenAny(uploading.Task, running);
        Assert.False(running.IsCompleted, cli.All);

        var stop = new Cli(cloud.Device);
        Assert.True(await stop.RunAsync("stop") == CliExit.Ok, stop.All);

        Assert.Equal(CliExit.Server, await EndedAsync(running, cli));
        Assert.Contains("se ha detenido antes de terminar la copia", cli.Error.ToString());
        await using var state = await cloud.Device.ClientStateAsync();
        Assert.Single(
            await state.GetCommandsAsync(LocalCommandState.Cancelled, Ct), c => c.Kind == LocalCommandKind.RunNow);

        // The next process closes what the cancelled command left open.
        await using var next = await Running.StartAsync(cloud.Device);
        var job = (await state.GetJobCopiesAsync(Ct))[0].JobId;
        await UntilAsync(
            async () => (await state.GetLatestRunAsync(job, Ct))?.Phase == LocalRunPhase.Cancelled, "the local run");
        var response = await SendAsync(cloud.Host, HttpMethod.Get, $"/api/backup/jobs/{job}/runs", null, cloud.Pwa);
        var runs = (await JsonAsync(response)).GetProperty("items");
        Assert.Equal("cancelled", Assert.Single(runs.EnumerateArray()).GetProperty("state").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task A_foreground_agent_that_fails_ends_run_now()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkedAsync(cloud);
        var cli = new Cli(cloud.Device);
        var open = cli.Context.Services.OpenState;
        var opened = 0;
        cli.Context = cli.Context with
        {
            Services = cli.Context.Services with
            {
                // The first one is the check before starting; the second, the agent.
                OpenState = ct => ++opened == 1 ? open(ct) : throw new IOException("disk failure"),
            },
        };
        using var giveUp = new CancellationTokenSource();

        var exit = await EndedAsync(cli.RunUntilAsync(giveUp.Token, "run-now"), cli);

        Assert.Equal(CliExit.Server, exit);
        Assert.Contains("se ha detenido antes de terminar la copia", cli.Error.ToString());
        Assert.Contains("disk failure", cli.Error.ToString());
        await using var state = await cloud.Device.ClientStateAsync();
        Assert.Single(await state.GetCommandsAsync(LocalCommandState.Cancelled, Ct));
    }

    [Fact]
    public async Task Run_now_wait_ends_when_the_background_process_stops_and_the_copy_stays_pending()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var uploading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var front = await HoldingUploadsAsync(cloud, uploading);
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Fotos");
        AddFiles(cloud.Device, 3);
        await using var agent = await Running.StartAsync(
            cloud.Device, cloud.Device.Agent(tune: o => Quick(o) with { StopTimeout = TimeSpan.FromMilliseconds(500) }));
        var cli = new Cli(cloud.Device);
        using var giveUp = new CancellationTokenSource();
        var running = cli.RunUntilAsync(giveUp.Token, "run-now", "--wait");
        await Task.WhenAny(uploading.Task, running);
        Assert.False(running.IsCompleted, cli.All);

        // It ends its process without waiting for the copy.
        await agent.StopAsync();

        Assert.Equal(CliExit.Server, await EndedAsync(running, cli));
        Assert.Contains("la copia queda pendiente", cli.Error.ToString());
        Assert.Empty(await agent.State.GetCommandsAsync(LocalCommandState.Cancelled, Ct));
        Assert.Single(
            [.. await agent.State.GetCommandsAsync(LocalCommandState.Queued, Ct), .. await agent.State.GetCommandsAsync(LocalCommandState.Running, Ct)],
            c => c.Kind == LocalCommandKind.RunNow);
    }

    [Fact]
    public async Task Run_now_wait_says_what_was_not_copied()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        await LinkWithDocsAsync(cloud);
        await BackUpAsync(cloud);
        Directory.Move(cloud.Device.Source, cloud.Device.Source + "-away");
        var cli = new Cli(cloud.Device);

        var exit = await cli.RunAsync("run-now", "--wait");

        // The Run ended, as the server also says; what is missing is told and not left to be guessed.
        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Contains("Docs: completada con 1 incidencia", cli.Out.ToString());
        Assert.Contains("no se encontró el origen", cli.Out.ToString());
        Directory.Move(cloud.Device.Source + "-away", cloud.Device.Source);
    }
}

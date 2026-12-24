using System.Text.Json.Nodes;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Agent.Pc.State.Sqlite;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

public sealed partial class BackgroundAgentTests
{
    private const string HourlySchedule =
        """{"kind":"interval","intervalMinutes":60,"timeZone":"Europe/Madrid","wifiOnly":false,"chargingOnly":false}""";

    private static JobCopy Copy(string name, string schedule = HourlySchedule, Guid? id = null)
    {
        var job = id ?? Guid.NewGuid();
        var json = $$"""
            {"id":"{{job}}","name":"{{name}}","revision":1,"enabled":true,"deviceRootNodeId":"{{Guid.NewGuid()}}","deleteMode":"propagate",
             "schedule":{{schedule}},"sources":[{"name":"Fotos","clientPath":"/x"}],"runRequested":false}
            """;
        return new JobCopy(job, 1, true, json, DateTimeOffset.UtcNow);
    }

    private static string Cron(string expression) =>
        $$"""{"kind":"cron","cron":"{{expression}}","timeZone":"Europe/Madrid","wifiOnly":false,"chargingOnly":false}""";

    private static async Task<Device> LinkedOfflineAsync(string? caSha256, params JobCopy[] jobs)
    {
        var device = new Device();
        await device.SaveCredentialAsync(new Uri("http://127.0.0.1:1"), "refresh-secret", Guid.NewGuid());
        var store = new LinuxCredentialStore(device.Paths.Config);
        await store.SaveAsync((await store.LoadAsync(Ct))! with { CaCertificateSha256 = caSha256 }, Ct);
        await using var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct);
        await state.ReplaceJobCopiesAsync(jobs, null, Ct);
        return device;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a certificate")]
    public async Task Status_refresh_with_a_missing_or_unreadable_root_certificate_still_shows_the_rest(string? content)
    {
        using var device = await LinkedOfflineAsync(new string('A', 64), Copy("Fotos"));
        if (content is not null)
            await File.WriteAllTextAsync(Path.Combine(device.Paths.Config.Value, "ca.pem"), content, Ct);
        var cli = new Cli(device);

        var exit = await cli.RunAsync("status", "--refresh");

        Assert.True(exit == CliExit.Ok, $"exit {exit}: {cli.All}");
        Assert.Contains("Job: Fotos", cli.Out.ToString());
        Assert.Contains("certificado raíz", cli.All);
    }

    [Fact]
    public async Task Status_shows_the_other_jobs_when_one_cannot_be_read_or_scheduled()
    {
        var broken = new JobCopy(Guid.NewGuid(), 1, true, "{", DateTimeOffset.UtcNow);
        var odd = Copy("Rara", """{"kind":"cron","cron":"0 3 * * *","timeZone":null,"wifiOnly":false,"chargingOnly":false}""");
        using var device = await LinkedOfflineAsync(null, broken, odd, Copy("Fotos"));
        var cli = new Cli(device);

        var exit = await cli.RunAsync("status");

        Assert.True(exit == CliExit.Ok, $"exit {exit}: {cli.All}");
        Assert.Contains("Job: Fotos", cli.Out.ToString());
        Assert.Contains("Job: Rara", cli.Out.ToString());
        Assert.Contains(broken.JobId.ToString(), cli.Out.ToString());
    }

    [Fact]
    public async Task Status_with_a_damaged_credential_shows_the_local_copy()
    {
        using var device = await LinkedOfflineAsync(null, Copy("Fotos"));
        await File.WriteAllTextAsync(Path.Combine(device.Paths.Config.Value, "credential.json"), "{", Ct);
        var cli = new Cli(device);

        var exit = await cli.RunAsync("status");

        Assert.True(exit == CliExit.Ok, $"exit {exit}: {cli.All}");
        Assert.Contains("Job: Fotos", cli.Out.ToString());
        Assert.Contains("credencial", cli.All);
    }

    [Theory]
    [InlineData(StartupRegistrationStatus.Registered, null, "activado")]
    [InlineData(StartupRegistrationStatus.Registered, "task", "activado")]
    [InlineData(StartupRegistrationStatus.Registered, "run", "activado")]
    [InlineData(StartupRegistrationStatus.NotRegistered, null, "no activado")]
    [InlineData(StartupRegistrationStatus.Disabled, null, "no activado")]
    [InlineData(StartupRegistrationStatus.Unavailable, null, "no disponible")]
    public async Task Status_shows_how_the_agent_starts(StartupRegistrationStatus status, string? mechanism, string expected)
    {
        using var device = new Device();
        var cli = new Cli(device);
        cli.Context = cli.Context with
        {
            Startup = new FakeStartup(new StartupRegistrationState(status)),
            StartupMechanism = () => mechanism,
        };

        await cli.RunAsync("status", "--json");
        var json = JsonNode.Parse(cli.Out.ToString())!;
        var text = new Cli(device) { Context = cli.Context with { Out = new StringWriter() } };
        await CliApplication.RunAsync(["status"], text.Context, Ct);
        var output = text.Context.Out.ToString()!;

        Assert.Equal(expected, (string?)json["startup"]?["status"]);
        Assert.Equal(mechanism, (string?)json["startup"]?["mechanism"]);
        Assert.Contains($"Arranque automático: {expected}", output);
        Assert.Equal(mechanism == "task", output.Contains("tarea programada", StringComparison.Ordinal));
        Assert.Equal(mechanism == "run", output.Contains("no se reinicia sola", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("interval", "cada 60 min")]
    [InlineData("30 2 * * *", "cada día a las 02:30")]
    [InlineData("0 3 * * 1", "a las 03:00 los lunes")]
    [InlineData("0 3 * * 1,4", "a las 03:00 los lunes y jueves")]
    [InlineData("0 3 * * 1-5", "a las 03:00 de lunes a viernes")]
    [InlineData("0 3 * * 0,6", "a las 03:00 los domingos y sábados")]
    [InlineData("15 4 1 * *", "a las 04:15 el día 1 de cada mes")]
    [InlineData("*/5 * * * *", "según la expresión cron «*/5 * * * *»")]
    public async Task Status_says_the_schedule_in_words(string schedule, string expected)
    {
        using var device = await LinkedOfflineAsync(null, Copy("Fotos", schedule == "interval" ? HourlySchedule : Cron(schedule)));
        var cli = new Cli(device);

        await cli.RunAsync("status");

        Assert.Contains($"Pauta: {expected}{Environment.NewLine}", cli.Out.ToString());
    }

    [Theory]
    [InlineData(LocalRunPhase.Done, null, "completada")]
    [InlineData(LocalRunPhase.Cancelled, "cancelled", "cancelada")]
    [InlineData(LocalRunPhase.Failed, "quota_exceeded", "fallida (quota_exceeded)")]
    [InlineData(LocalRunPhase.Uploading, null, "en curso")]
    public async Task Status_says_the_last_run_in_Spanish(LocalRunPhase phase, string? reason, string expected)
    {
        var job = Copy("Fotos");
        using var device = await LinkedOfflineAsync(null, job);
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct))
        {
            var now = DateTimeOffset.UtcNow;
            await state.SaveRunAsync(
                new LocalRun(Guid.NewGuid(), job.JobId, 1, null, DeviceCloud.Contracts.Backup.V1.RunTrigger.Manual, LocalRunKind.Normal, phase, Guid.NewGuid(), now,
                    phase == LocalRunPhase.Uploading ? null : now, reason, null), Ct);
        }

        var cli = new Cli(device);

        await cli.RunAsync("status");

        Assert.Contains($", {expected}{Environment.NewLine}", cli.Out.ToString());
    }

    [Fact]
    public async Task Status_says_where_the_new_version_is_downloaded()
    {
        using var device = await LinkedOfflineAsync(null);
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct))
        {
            await state.SaveStatusNoteAsync(new StatusNote("updateAvailable", StatusSeverity.Info,
                """{"version":"1.2.3"}""", DateTimeOffset.UtcNow), Ct);
        }

        var cli = new Cli(device);

        await cli.RunAsync("status");

        Assert.Contains(
            "Hay una versión nueva (1.2.3): descárgala desde la PWA (Dispositivos → Instalar el agente)", cli.Out.ToString());
    }

    [Fact]
    public async Task Status_refresh_makes_the_running_process_poll_now()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var device = cloud.Device;
        var link = new Cli(device, typed: await cloud.CodeAsync());
        Assert.True(await link.RunAsync("link", cloud.Front.Url.ToString()) == CliExit.Ok, link.All);
        var deviceId = (await CredentialAsync(device))!.DeviceId;
        await cloud.AddJobAsync(deviceId, "Fotos");
        await using var agent = await Running.StartAsync(device);
        await UntilAsync(async () => (await agent.State.GetJobCopiesAsync(Ct)).Count == 1, "the first poll");
        await cloud.AddJobAsync(deviceId, "Musica", spaceName: "Musica");
        var cli = new Cli(device);

        var exit = await cli.RunAsync("status", "--refresh", "--json");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Equal(2, JsonNode.Parse(cli.Out.ToString())!["jobs"]!.AsArray().Count);
        Assert.Empty(await agent.State.GetCommandsAsync(LocalCommandState.Queued, Ct));
    }

    [Fact]
    public async Task Status_refresh_does_not_wait_forever_for_a_process_that_does_not_answer()
    {
        using var device = await LinkedOfflineAsync(null, Copy("Fotos"));
        await using var held = await device.Environment.TryAcquireInstanceLockAsync(Ct);
        var cli = new Cli(device, answer: TimeSpan.FromSeconds(1));

        var exit = await cli.RunAsync("status", "--refresh");

        Assert.True(exit == CliExit.Ok, cli.All);
        Assert.Contains("no ha respondido", cli.Error.ToString());
        Assert.Contains("Job: Fotos", cli.Out.ToString());
        await using var state = await SqliteAgentStateStore.OpenClientAsync(device.Paths.State, null, Ct);
        Assert.Empty(await state.GetCommandsAsync(LocalCommandState.Queued, Ct));
        Assert.Single(await state.GetCommandsAsync(LocalCommandState.Cancelled, Ct));
    }
}

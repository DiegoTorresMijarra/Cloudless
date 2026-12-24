using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Agent.Pc.State.Sqlite;
using Microsoft.AspNetCore.Http;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0203: what linking keeps and replaces, cancelling a copy and the real terminal.</summary>
public sealed partial class BackgroundAgentTests
{
    private static X509Certificate2 RootCertificate(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private static string CaPath(Device device) => Path.Combine(device.Paths.Config.Value, "ca.pem");

    private static async Task<string> LinkedAsync(Cloud cloud, Uri? through = null, string? relink = null)
    {
        var code = relink is null ? await cloud.CodeAsync() : await cloud.RelinkCodeAsync(Guid.Parse(relink));
        var link = new Cli(cloud.Device, typed: code);
        Assert.True(await link.RunAsync("link", (through ?? cloud.Front.Url).ToString()) == CliExit.Ok, link.All);
        return (await CredentialAsync(cloud.Device))!.DeviceId.ToString();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_with_a_root_certificate_keeps_it_and_its_fingerprint(bool der)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        using var root = RootCertificate("Casa");
        var file = Path.Combine(cloud.Device.Home, "root.crt");
        if (der)
            await File.WriteAllBytesAsync(file, root.RawData, Ct);
        else
            await File.WriteAllTextAsync(file, root.ExportCertificatePem(), Ct);
        var cli = new Cli(cloud.Device, typed: await cloud.CodeAsync());

        var exit = await cli.RunAsync("link", cloud.Front.Url.ToString(), "--ca-cert", file);

        Assert.True(exit == CliExit.Ok, cli.All);
        using var saved = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(CaPath(cloud.Device), Ct));
        Assert.Equal(root.Thumbprint, saved.Thumbprint);
        Assert.Equal(
            root.GetCertHashString(HashAlgorithmName.SHA256), (await CredentialAsync(cloud.Device))!.CaCertificateSha256,
            ignoreCase: true);
    }

    [Fact]
    public async Task A_damaged_root_certificate_exits_with_1_before_asking_anything()
    {
        using var device = new Device();
        using var server = new Silent();
        var file = Path.Combine(device.Home, "root.crt");
        await File.WriteAllTextAsync(file, "-----BEGIN CERTIFICATE-----\nnot base64\n-----END CERTIFICATE-----\n", Ct);
        var cli = new Cli(device, typed: "ABCD-EFGH");

        var exit = await cli.RunAsync("link", server.Url.ToString(), "--ca-cert", file);

        Assert.True(exit == CliExit.Usage, cli.All);
        Assert.Contains("--ca-cert", cli.Error.ToString());
        Assert.False(server.Called);
        Assert.Null(await CredentialAsync(device));
    }

    [Fact]
    public async Task A_saved_root_certificate_with_another_fingerprint_is_not_trusted()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var requests = 0;
        await using var front = await Front.StartAsync(cloud.Host, _ =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(false);
        });
        using var root = RootCertificate("Casa");
        var file = Path.Combine(cloud.Device.Home, "root.crt");
        await File.WriteAllTextAsync(file, root.ExportCertificatePem(), Ct);
        var link = new Cli(cloud.Device, typed: await cloud.CodeAsync());
        Assert.True(await link.RunAsync("link", front.Url.ToString(), "--ca-cert", file) == CliExit.Ok, link.All);
        using var other = RootCertificate("Otra");
        await File.WriteAllTextAsync(CaPath(cloud.Device), other.ExportCertificatePem(), Ct);
        var before = requests;

        var run = new Cli(cloud.Device);
        var exit = await run.RunAsync("run-now");
        var status = new Cli(cloud.Device);
        var shown = await status.RunAsync("status", "--refresh");

        Assert.True(exit == CliExit.Usage, run.All);
        Assert.Contains("certificado raíz", run.Error.ToString());
        Assert.True(shown == CliExit.Ok, status.All);
        Assert.Contains("certificado raíz", status.All);
        Assert.Equal(before, requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_link_keeps_the_previous_credential_and_root_certificate(bool background)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var deviceId = await LinkedAsync(cloud);
        using var previous = RootCertificate("Anterior");
        await File.WriteAllTextAsync(CaPath(cloud.Device), previous.ExportCertificatePem(), Ct);
        var store = new LinuxCredentialStore(cloud.Device.Paths.Config);
        var fingerprint = previous.GetCertHashString(HashAlgorithmName.SHA256);
        await store.SaveAsync((await store.LoadAsync(Ct))! with { CaCertificateSha256 = fingerprint }, Ct);
        await using var agent = background ? await Running.StartAsync(cloud.Device) : null;
        using var next = RootCertificate("Nueva");
        var file = Path.Combine(cloud.Device.Home, "root.crt");
        await File.WriteAllTextAsync(file, next.ExportCertificatePem(), Ct);
        var cli = new Cli(cloud.Device, typed: "ABCD-EFGH");

        var exit = await cli.RunAsync("link", cloud.Front.Url.ToString(), "--ca-cert", file);

        Assert.True(exit == CliExit.Server, cli.All);
        var kept = (await CredentialAsync(cloud.Device))!;
        Assert.Equal(deviceId, kept.DeviceId.ToString());
        Assert.Equal(fingerprint, kept.CaCertificateSha256);
        Assert.Equal(previous.ExportCertificatePem(), await File.ReadAllTextAsync(CaPath(cloud.Device), Ct));
    }

    [Fact]
    public async Task A_lost_answer_to_the_link_is_not_asked_twice()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var requests = 0;
        using var upstream = new HttpClient { BaseAddress = cloud.Front.Url };
        // The server consumes the code and the connection is cut before the answer.
        await using var front = await Front.StartAsync(cloud.Host, async context =>
        {
            if (!context.Request.Path.StartsWithSegments("/connect"))
                return false;
            Interlocked.Increment(ref requests);
            var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            var content = new ByteArrayContent(body.ToArray());
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(context.Request.ContentType!);
            using var consumed = await upstream.PostAsync(context.Request.Path.Value, content);
            Assert.True(consumed.IsSuccessStatusCode);
            context.Abort();
            return true;
        });
        var code = await cloud.CodeAsync();
        var cli = new Cli(cloud.Device, typed: code);

        var exit = await cli.RunAsync("link", front.Url.ToString());

        Assert.True(exit == CliExit.Server, cli.All);
        Assert.Equal(1, requests);
        Assert.Contains("Este equipo no llegó a conectarse", cli.Error.ToString());
        Assert.Null(await CredentialAsync(cloud.Device));
        var again = new Cli(cloud.Device, typed: code);
        Assert.Equal(CliExit.Server, await again.RunAsync("link", cloud.Front.Url.ToString()));
        Assert.Contains("invalid_grant", again.Error.ToString());
    }

    [Fact]
    public async Task Linking_as_another_device_starts_the_state_again_and_deletes_nothing_in_the_server()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        List<string> deletes = [];
        await using var front = await Front.StartAsync(cloud.Host, context =>
        {
            if (HttpMethods.IsDelete(context.Request.Method))
                deletes.Add(context.Request.Path);
            return Task.FromResult(false);
        });
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Fotos");
        var stale = Guid.NewGuid();
        await using (var state = await SqliteAgentStateStore.OpenOwnerAsync(cloud.Device.Paths.State, null, Ct))
        {
            await state.ReplaceJobCopiesAsync([new JobCopy(stale, 1, true, "{}", DateTimeOffset.UtcNow)], "\"old\"", Ct);
            // A poll replaces the copies anyway: only forgetting the device removes the index.
            await state.SaveIndexEntriesAsync(
                [new IndexEntry(stale, "Fotos", "a.jpg", 1, DateTimeOffset.UtcNow, new string('a', 64), null, IndexEntryState.Confirmed, null, Guid.NewGuid(), DateTimeOffset.UtcNow)], Ct);
        }

        var now = await LinkedAsync(cloud, front.Url);
        Assert.NotEqual(deviceId.ToString(), now);

        await using var after = await SqliteAgentStateStore.OpenOwnerAsync(cloud.Device.Paths.State, null, Ct);
        Assert.Equal(now, await after.GetConfigAsync(AgentConfigKeys.DeviceId, Ct));
        Assert.DoesNotContain(await after.GetJobCopiesAsync(Ct), c => c.JobId == stale);
        Assert.Empty(await after.GetIndexEntriesAsync(stale, "Fotos", Ct));
        Assert.Empty(deletes);
        var kept = await SendAsync(cloud.Host, HttpMethod.Get, "/api/backup/jobs", null, cloud.Pwa);
        Assert.Contains("Fotos", await kept.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Relinking_the_same_device_keeps_the_index_and_the_process_uses_the_new_credential()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        string? bearer = null;
        await using var front = await Front.StartAsync(cloud.Host, context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
                bearer = context.Request.Headers.Authorization;
            return Task.FromResult(false);
        });
        var deviceId = await LinkedAsync(cloud, front.Url);
        await cloud.AddJobAsync(Guid.Parse(deviceId), "Fotos");
        await using var agent = await Running.StartAsync(cloud.Device);
        await UntilAsync(async () => (await agent.State.GetJobCopiesAsync(Ct)).Count == 1, "the copy of the jobs");
        var job = (await agent.State.GetJobCopiesAsync(Ct))[0].JobId;
        var first = new Cli(cloud.Device);
        Assert.True(await first.RunAsync("run-now", "--wait") == CliExit.Ok, first.All);
        var index = await agent.State.GetIndexEntriesAsync(job, "Fotos", Ct);
        Assert.Single(index);
        var old = bearer;

        Assert.Equal(deviceId, await LinkedAsync(cloud, front.Url, relink: deviceId));

        bearer = null;
        var status = new Cli(cloud.Device);
        Assert.Equal(CliExit.Ok, await status.RunAsync("status", "--refresh"));
        await UntilAsync(() => Task.FromResult(bearer is not null), "a request of the process");
        Assert.NotEqual(old, bearer);
        Assert.Equal(index, await agent.State.GetIndexEntriesAsync(job, "Fotos", Ct));
        Assert.DoesNotContain(await agent.State.GetStatusNotesAsync(Ct), n => n.Key == "relinkRequired");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_a_waited_copy_exits_with_130_and_cancels_the_run_in_both_sides(bool background)
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        var uploading = false;
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var front = await Front.StartAsync(cloud.Host, async context =>
        {
            if (!context.Request.Path.StartsWithSegments("/uploads") && !context.Request.Path.StartsWithSegments("/api/uploads"))
                return false;
            uploading = true;
            // Held, not broken: what is in flight finishes once the copy has been cancelled.
            await released.Task.WaitAsync(context.RequestAborted);
            return false;
        });
        var deviceId = Guid.Parse(await LinkedAsync(cloud, front.Url));
        await cloud.AddJobAsync(deviceId, "Fotos");
        AddFiles(cloud.Device, 20);
        await using var agent = background ? await Running.StartAsync(cloud.Device) : null;
        var cli = new Cli(cloud.Device);
        using var stop = new CancellationTokenSource();

        var running = cli.RunUntilAsync(stop.Token, "run-now", "--wait");
        await UntilAsync(() => Task.FromResult(uploading || running.IsCompleted), "the upload");
        Assert.False(running.IsCompleted, cli.All);
        await using var state = await cloud.Device.ClientStateAsync();
        await stop.CancelAsync();
        await UntilAsync(
            async () => (await state.GetCommandsAsync(LocalCommandState.Cancelled, Ct)).Count == 1, "the cancelled command");
        // Time for the process that runs it to hear of it.
        await Task.Delay(2000, Ct);
        released.SetResult();

        Assert.Equal(CliExit.Interrupted, await running);
        var job = (await state.GetJobCopiesAsync(Ct))[0].JobId;
        await UntilAsync(
            async () => (await state.GetLatestRunAsync(job, Ct))?.Phase == LocalRunPhase.Cancelled, "the local run");
        var response = await SendAsync(cloud.Host, HttpMethod.Get, $"/api/backup/jobs/{job}/runs", null, cloud.Pwa);
        var runs = (await JsonAsync(response)).GetProperty("items");
        Assert.Equal("cancelled", Assert.Single(runs.EnumerateArray()).GetProperty("state").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task Status_as_json_is_complete_and_has_no_secrets()
    {
        await using var cloud = await Cloud.StartAsync(fixture);
        List<string> bearers = [];
        await using var front = await Front.StartAsync(cloud.Host, context =>
        {
            if (context.Request.Headers.Authorization.ToString() is { Length: > 7 } header)
                bearers.Add(header[7..]);
            return Task.FromResult(false);
        });
        var code = await cloud.CodeAsync();
        var link = new Cli(cloud.Device, typed: code);
        Assert.True(await link.RunAsync("link", front.Url.ToString()) == CliExit.Ok, link.All);
        await cloud.AddJobAsync((await CredentialAsync(cloud.Device))!.DeviceId, "Fotos");
        var run = new Cli(cloud.Device);
        Assert.True(await run.RunAsync("run-now", "--wait") == CliExit.Ok, run.All);
        var cli = new Cli(cloud.Device);

        var exit = await cli.RunAsync("status", "--json");

        Assert.True(exit == CliExit.Ok, cli.All);
        var status = JsonNode.Parse(cli.Out.ToString())!.AsObject();
        Assert.Equal(
            ["backgroundRunning", "credential", "deviceId", "deviceName", "jobs", "logPath", "notes", "serverReachable", "servers",
                "startup", "warnings"],
            status.Select(p => p.Key).Order(StringComparer.Ordinal));
        var job = status["jobs"]![0]!.AsObject();
        Assert.Equal(
            ["enabled", "id", "lastRun", "name", "nextRun", "schedule", "sources"], job.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("Done", (string?)job["lastRun"]!["phase"]);
        Assert.Equal("linked", (string?)status["credential"]);
        var secrets = bearers.Append((await CredentialAsync(cloud.Device))!.RefreshToken).Append(code).ToList();
        Assert.True(secrets.Count > 2);
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, cli.All));
    }

    // The agent under a pseudo-terminal: what is typed goes through the terminal, as for a person.
    private static async Task<string> AtTerminalAsync(Device device, Uri server, string typed)
    {
        var line = $"trap : INT; dotnet '{AgentDll()}' link {server} --allow-privileged; echo EXIT=$?; stty -a";
        var start = new ProcessStartInfo("script") { RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var argument in (string[])["-q", "-f", "-c", line, "/dev/null"])
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in device.Variables)
            start.Environment[key] = value;
        start.Environment["SHELL"] = "/bin/sh";
        start.Environment["TERM"] = "xterm";
        var output = new StringBuilder();
        using var process = Process.Start(start)!;
        try
        {
            var reading = Task.Run(async () =>
            {
                var buffer = new char[256];
                int read;
                while ((read = await process.StandardOutput.ReadAsync(buffer)) > 0)
                {
                    lock (output)
                        output.Append(buffer, 0, read);
                }
            });
            await UntilAsync(() => Task.FromResult(Read().Contains("Código de vinculación:", StringComparison.Ordinal)), "the prompt");
            // The prompt is written just before the terminal is read.
            await Task.Delay(1000, Ct);
            await process.StandardInput.WriteAsync(typed);
            await process.StandardInput.FlushAsync(Ct);
            await UntilAsync(() => Task.FromResult(Read().Contains("EXIT=", StringComparison.Ordinal)), "the exit");
            await reading.WaitAsync(Patience);
            return Read();
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        string Read()
        {
            lock (output)
                return output.ToString();
        }
    }

    private static void AssertTerminalRestored(string output)
    {
        var settings = output[output.IndexOf("EXIT=", StringComparison.Ordinal)..].Split([' ', '\n', '\r', ';']);
        Assert.Contains("echo", settings);
        Assert.Contains("icanon", settings);
    }

    [Fact]
    public async Task At_a_terminal_the_code_is_not_shown_while_it_is_typed()
    {
        using var device = new Device();

        // Nobody listens: the link fails after reading the code.
        var output = await AtTerminalAsync(device, new Uri("http://127.0.0.1:1"), "SECRET-CODE\r");

        Assert.Contains("EXIT=2", output);
        Assert.DoesNotContain("SECRET", output);
        AssertTerminalRestored(output);
    }

    [Fact]
    public async Task Ctrl_c_at_the_code_prompt_exits_with_130_and_leaves_the_terminal_as_it_was()
    {
        using var device = new Device();
        using var server = new Silent();

        var output = await AtTerminalAsync(device, server.Url, "SECR\u0003");

        Assert.Contains("EXIT=130", output);
        Assert.DoesNotContain("SECR", output);
        Assert.False(server.Called);
        AssertTerminalRestored(output);
    }
}

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;
using Microsoft.AspNetCore.Http;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0214: the agent process really dies, is launched again and the whole final state is checked.</summary>
public sealed partial class BackgroundAgentTests
{
    private const int FileCount = 50;

    /// <summary>
    /// A death point: either one call of a port of the agent (the process kills itself) or one request, killed from here before
    /// the server gets it, after the server answered and before the agent reads it, or with half of its body delivered.
    /// </summary>
    private sealed record Point(string Name, string? Port = null, string? Method = null, string Path = "", int Nth = 1, bool Half = false);

    private static readonly Point[] Points =
    [
        new("scan", Port: "IFileSystem.OpenReadAsync:before:25"),
        new("scanned, before the plan is saved", Port: "IAgentStateStore.SaveRunEntriesAsync:before:1"),
        new("between batches", Method: "POST", Path: "/manifest", Nth: 2),
        new("closing", Method: "POST", Path: "/plan/close"),
        new("in the middle of a PATCH", Method: "PATCH", Nth: 7, Half: true),
        new("after the last PATCH", Method: "PATCH", Nth: FileCount),
        new("after complete", Method: "POST", Path: "/complete"),
        new("before writing the result and the index", Port: "IAgentStateStore.SaveEntryResultsAsync:before:5"),
        new("after writing the result and the index", Port: "IAgentStateStore.SaveEntryResultsAsync:after:5"),
        new("before confirming the index", Port: "IAgentStateStore.SaveIndexEntriesAsync:before:1"),
        new("after confirming the index", Port: "IAgentStateStore.SaveIndexEntriesAsync:after:1"),
    ];

    private sealed class Child : IDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _output = new();

        public Child(Device device, string? crash, params string[] args)
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(CrashHarness).Assembly.Location);
            foreach (var argument in args)
                start.ArgumentList.Add(argument);
            foreach (var (key, value) in device.Variables)
                start.Environment[key] = value;
            start.Environment[CrashHarness.Variable] = crash ?? "";
            _process = Process.Start(start)!;
            _process.OutputDataReceived += Keep;
            _process.ErrorDataReceived += Keep;
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        public string Output
        {
            get
            {
                lock (_output)
                    return _output.ToString();
            }
        }

        public bool Exited => _process.HasExited;

        public void Kill() => _process.Kill();

        public async Task<int> ExitAsync()
        {
            await _process.WaitForExitAsync().WaitAsync(Patience);
            return _process.ExitCode;
        }

        public async Task KilledAsync(string what)
        {
            var exit = -1;
            try
            {
                exit = await ExitAsync();
            }
            catch (TimeoutException)
            {
                Assert.Fail($"{what}: the process did not reach the point\n{Output}");
            }

            Assert.True(exit == 137, $"{what}: it was to die by SIGKILL and ended with {exit}\n{Output}");
        }

        public void Dispose()
        {
            if (!_process.HasExited)
                _process.Kill();
            _process.WaitForExit();
            _process.Dispose();
        }

        private void Keep(object sender, DataReceivedEventArgs e)
        {
            lock (_output)
                _output.AppendLine(e.Data);
        }
    }

    /// <summary>One server with a proxy in front that can kill, count and hold; several devices can be linked to it.</summary>
    private sealed class Crashes : IAsyncDisposable
    {
        public Cloud Cloud = null!;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Requests = [];
        public Point? Armed;
        public Child? Victim;
        public Func<HttpContext, Task>? Gate;
        private int _seen;
        private HttpClient? _direct;

        public static async Task<Crashes> StartAsync(DeviceCloud.Integration.Tests.Identity.IdentityDatabaseFixture fixture, (string, string)? setting = null)
        {
            var crashes = new Crashes();
            crashes.Cloud = await Cloud.StartAsync(fixture, crashes.AnswerAsync, setting);
            crashes._direct = new HttpClient(crashes.Cloud.Host.Factory.Server.CreateHandler()) { BaseAddress = new Uri("https://localhost") };
            return crashes;
        }

        public void Arm(Point point, Child victim) => (Armed, Victim, _seen) = (point, victim, 0);

        private async Task<bool> AnswerAsync(HttpContext context)
        {
            var path = context.Request.Path.Value!;
            var method = context.Request.Method;
            Requests.Enqueue($"{method} {path}");
            if (Gate is { } gate)
                await gate(context);
            if (Armed is { Method: { } wanted } point && wanted == method && path.EndsWith(point.Path, StringComparison.Ordinal)
                && Interlocked.Increment(ref _seen) == point.Nth)
            {
                Armed = null;
                using var lost = await ForwardAsync(context, point.Half);
                Assert.True(lost.IsSuccessStatusCode, $"{point.Name}: {lost.StatusCode}");
                Victim!.Kill();
                context.Abort();
                return true;
            }

            if (path != "/api/backup/protocol")
                return false;

            // Small batches, so that fifty files take several.
            using var response = await ForwardAsync(context, half: false);
            var limits = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.NotNull(limits["limits"]?["batchMaxEntries"]);
            limits["limits"]!["batchMaxEntries"] = 10;
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(limits.ToJsonString());
            return true;
        }

        private async Task<HttpResponseMessage> ForwardAsync(HttpContext context, bool half)
        {
            using var request = new HttpRequestMessage(
                new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString.ToString());
            var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            var bytes = body.ToArray();
            if (half)
                bytes = bytes[..(bytes.Length / 2)];
            if (bytes.Length > 0 || context.Request.ContentType is not null)
                request.Content = new ByteArrayContent(bytes);
            foreach (var (name, values) in context.Request.Headers)
            {
                if (name is "Host" or "Content-Length" or "Connection" or "Transfer-Encoding")
                    continue;
                if (!request.Headers.TryAddWithoutValidation(name, values.AsEnumerable()))
                    request.Content?.Headers.TryAddWithoutValidation(name, values.AsEnumerable());
            }

            return await _direct!.SendAsync(request);
        }

        public async Task<(Device Device, Guid DeviceId, Guid Folder, Guid JobId)> DeviceAsync(string name, int files = FileCount)
        {
            var device = new Device();
            File.Delete(Path.Combine(device.Source, "a.txt"));
            for (var i = 0; i < files; i++)
                File.WriteAllText(Path.Combine(device.Source, $"f{i:00}.txt"), name + new string((char)('a' + (i % 26)), 3000 + i)); // unique: the server would not ask for content it has

            var sink = new Sink();
            using var channel = new DeviceCloudChannel(
                new DeviceCloudClientOptions([Cloud.Front.Url], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null), sink);
            var linked = await channel.Session.LinkAsync(Cloud.Front.Url, await Cloud.CodeAsync(), name, "linux", Ct);
            await device.SaveCredentialAsync(Cloud.Front.Url, sink.Stored!.RefreshToken, linked.DeviceId);

            var root = await LoginAsync(Cloud.Host, "root");
            var space = await JsonAsync(await SendAsync(Cloud.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = Cloud.Lucia }, root));
            var folder = space.GetProperty("rootNodeId").GetGuid();
            var job = await SendAsync(Cloud.Host, HttpMethod.Post, "/api/backup/jobs", new
            {
                deviceId = linked.DeviceId, name, targetFolderId = folder,
                sources = new[] { new { name = "Fotos", clientPath = device.Source } },
                schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
                deleteMode = "propagate",
            }, Cloud.Pwa);
            Assert.Equal(HttpStatusCode.Created, job.StatusCode);
            return (device, linked.DeviceId, folder, (await JsonAsync(job)).GetProperty("id").GetGuid());
        }

        /// <summary>Every file below the folder, by name, with its id and the hash of its current content.</summary>
        public async Task<List<(string Name, Guid Id)>> FilesAsync(Guid folder)
        {
            var found = new List<(string, Guid)>();
            var folders = new Queue<Guid>([folder]);
            while (folders.TryDequeue(out var next))
            {
                string? cursor = null;
                do
                {
                    var page = await JsonAsync(await SendAsync(Cloud.Host, HttpMethod.Get,
                        $"/api/nodes/{next}/children?limit=200{(cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))}", null, Cloud.Pwa));
                    foreach (var child in page.GetProperty("items").EnumerateArray())
                    {
                        var id = child.GetProperty("id").GetGuid();
                        if (string.Equals(child.GetProperty("kind").GetString(), "file", StringComparison.OrdinalIgnoreCase))
                            found.Add((child.GetProperty("name").GetString()!, id));
                        else
                            folders.Enqueue(id);
                    }

                    cursor = page.TryGetProperty("nextCursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                }
                while (cursor is not null);
            }

            return found;
        }

        /// <summary>The server holds exactly the files of the source, with their content and one Version each.</summary>
        public async Task AssertServerEqualsAsync(Guid folder, string source, string what)
        {
            var remote = await FilesAsync(folder);
            var local = Directory.GetFiles(source).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(local, remote.Select(f => f.Name).Order(StringComparer.Ordinal).ToList());
            foreach (var (name, id) in remote)
            {
                var versions = await JsonAsync(await SendAsync(Cloud.Host, HttpMethod.Get, $"/api/nodes/{id}/versions", null, Cloud.Pwa));
                var items = versions.ValueKind == JsonValueKind.Array ? versions : versions.GetProperty("items");
                Assert.True(items.GetArrayLength() == 1, $"{what}: {name} has {items.GetArrayLength()} versions");
                using var content = await SendAsync(Cloud.Host, HttpMethod.Get, $"/api/nodes/{id}/content", null, Cloud.Pwa);
                Assert.True(Enumerable.SequenceEqual(await content.Content.ReadAsByteArrayAsync(), await File.ReadAllBytesAsync(Path.Combine(source, name))),
                    $"{what}: {name} differs");
            }
        }

        public async Task<List<JsonElement>> RunsAsync(Guid jobId)
        {
            var page = await JsonAsync(await SendAsync(Cloud.Host, HttpMethod.Get, $"/api/backup/jobs/{jobId}/runs", null, Cloud.Pwa));
            return [.. (page.ValueKind == JsonValueKind.Array ? page : page.GetProperty("items")).EnumerateArray()];
        }

        public async ValueTask DisposeAsync()
        {
            _direct?.Dispose();
            await Cloud.DisposeAsync();
        }
    }

    /// <summary>Creates the state database, so that an order can be queued before the agent is launched.</summary>
    private static async Task<Guid> QueueRunAsync(Device device)
    {
        await using var state = await SqliteAgentStateStore.OpenOwnerAsync(device.Paths.State, null, Ct);
        return await AddRunNowAsync(state, null);
    }

    private static async Task DoneAsync(Child child, Device device, Guid command, string what)
    {
        await using var state = await device.ClientStateAsync();
        await UntilAsync(async () =>
        {
            Assert.False(child.Exited, $"{what}: the agent ended\n{child.Output}");
            return (await state.GetCommandAsync(command, Ct))!.State is LocalCommandState.Succeeded or LocalCommandState.Failed
                && (await state.GetUnfinishedRunsAsync(Ct)).Count == 0;
        }, $"{what}: the command\n{child.Output}");
        var ended = (await state.GetCommandAsync(command, Ct))!;
        Assert.True(ended.State == LocalCommandState.Succeeded, $"{what}: {ended.State} {ended}\n{child.Output}");
    }

    private static async Task AssertNothingLeftAsync(Crashes crashes, Device device, Guid folder, Guid jobId, string what)
    {
        await crashes.AssertServerEqualsAsync(folder, device.Source, what);
        var runs = await crashes.RunsAsync(jobId);
        Assert.All(runs, run => Assert.True(run.GetProperty("state").GetString() is not ("planning" or "uploading"), $"{what}: {run}"));
        await using var state = await device.ClientStateAsync();
        Assert.Empty(await state.GetUnfinishedRunsAsync(Ct));
        Assert.Empty(await state.GetPendingPlanAsync(jobId, Ct));
        var index = await state.GetIndexEntriesAsync(jobId, "Fotos", Ct);
        Assert.Equal(Directory.GetFiles(device.Source).Length, index.Count);
        Assert.All(index, e => Assert.True(e.State == IndexEntryState.Confirmed, $"{what}: {e.RelativePath} is {e.State}"));
    }

    /// <summary>Scenario "death in every phase of the Run", with one server for the whole table.</summary>
    [Fact]
    public async Task A_process_killed_at_any_point_of_a_run_ends_it_when_launched_again()
    {
        await using var crashes = await Crashes.StartAsync(fixture);
        foreach (var (point, number) in Points.Select((p, i) => (p, i)))
        {
            var (device, _, folder, jobId) = await crashes.DeviceAsync($"punto{number}");
            using var _ = device;
            var command = await QueueRunAsync(device);
            using (var victim = new Child(device, point.Port, "agent"))
            {
                if (point.Method is not null)
                    crashes.Arm(point, victim);
                await victim.KilledAsync(point.Name);
            }

            using var again = new Child(device, null, "agent");
            await DoneAsync(again, device, command, point.Name);
            await AssertNothingLeftAsync(crashes, device, folder, jobId, point.Name);

            // A deletion of the user still reaches the server: the checks above are not true because nothing can be deleted.
            File.Delete(Path.Combine(device.Source, "f07.txt"));
            var next = Guid.Empty;
            await using (var state = await device.ClientStateAsync())
                next = await AddRunNowAsync(state, null);
            await DoneAsync(again, device, next, point.Name + ", then a deletion");
            await AssertNothingLeftAsync(crashes, device, folder, jobId, point.Name + ", then a deletion");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_death_between_receiving_and_saving_a_refresh_is_forgiven_only_within_the_grace(bool late)
    {
        await using var crashes = await Crashes.StartAsync(
            fixture, late ? ("Identity:DeviceRefreshReuseLeeway", "00:00:01") : null);
        var (device, deviceId, folder, jobId) = await crashes.DeviceAsync("refresh", files: 3);
        using var _ = device;
        var command = await QueueRunAsync(device);
        var before = (await CredentialAsync(device))!.RefreshToken;
        using (var victim = new Child(device, "ICredentialStore.SaveAsync:before:1", "agent"))
            await victim.KilledAsync("refresh");
        Assert.Contains("POST /connect/token", crashes.Requests);
        Assert.Equal(before, (await CredentialAsync(device))!.RefreshToken);
        if (late)
            await Task.Delay(TimeSpan.FromSeconds(2));

        using var again = new Child(device, null, "agent");

        if (!late)
        {
            await DoneAsync(again, device, command, "fast relaunch");
            await AssertNothingLeftAsync(crashes, device, folder, jobId, "fast relaunch");
            return;
        }

        await using var state = await device.ClientStateAsync();
        await UntilNoteAsync(state, "relinkRequired");
        var status = new Cli(device);
        await status.RunAsync("status");
        Assert.Contains("Revincula", status.All, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("usa «link»", status.All, StringComparison.Ordinal);

        var cli = new Cli(device, typed: (await JsonAsync(await SendAsync(
            crashes.Cloud.Host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId }, crashes.Cloud.Pwa))).GetProperty("code").GetString()!);
        Assert.True(await cli.RunAsync("link", crashes.Cloud.Front.Url.ToString()) == CliExit.Ok, cli.All);
        Assert.Equal(deviceId, (await CredentialAsync(device))!.DeviceId);
        await UntilNoteAsync(state, "relinkRequired", present: false);
        await UntilAsync(async () => (await state.GetCommandAsync(command, Ct))!.State
            is LocalCommandState.Succeeded or LocalCommandState.Failed, "the first order");
        var next = await AddRunNowAsync(state, null);
        await DoneAsync(again, device, next, "relinked");
        await AssertNothingLeftAsync(crashes, device, folder, jobId, "relinked");
    }

    [Fact]
    public async Task A_deleted_state_database_sends_no_deletion_and_everything_is_unchanged()
    {
        await using var crashes = await Crashes.StartAsync(fixture);
        var (device, _, folder, jobId) = await crashes.DeviceAsync("borrado", files: 8);
        using var _d = device;
        var command = await QueueRunAsync(device);
        using (var first = new Child(device, null, "agent"))
            await DoneAsync(first, device, command, "full copy");
        foreach (var file in Directory.GetFiles(device.Paths.State.Value, "state.db*"))
            File.Delete(file);
        File.Delete(Path.Combine(device.Source, "f03.txt"));
        var patches = crashes.Requests.Count(r => r.StartsWith("PATCH", StringComparison.Ordinal));

        command = await QueueRunAsync(device);
        using var again = new Child(device, null, "agent");
        await DoneAsync(again, device, command, "without state");

        // The file deleted while there was no index stays in the server; nothing is sent again.
        Assert.Equal(8, (await crashes.FilesAsync(folder)).Count);
        Assert.Equal(patches, crashes.Requests.Count(r => r.StartsWith("PATCH", StringComparison.Ordinal)));
        await using var state = await device.ClientStateAsync();
        Assert.All(await state.GetIndexEntriesAsync(jobId, "Fotos", Ct), e => Assert.Equal(IndexEntryState.Confirmed, e.State));

        // The baseline has been made again: the next deletion does travel.
        File.Delete(Path.Combine(device.Source, "f04.txt"));
        await DoneAsync(again, device, await AddRunNowAsync(state, null), "after the new baseline");
        var left = (await crashes.FilesAsync(folder)).Select(f => f.Name).ToList();
        Assert.Contains("f03.txt", left);
        Assert.DoesNotContain("f04.txt", left);
        Assert.Equal(7, left.Count);
    }

    [Fact]
    public async Task A_second_process_and_a_run_now_do_not_reuse_the_refresh_token()
    {
        await using var crashes = await Crashes.StartAsync(fixture);
        var (device, _, folder, jobId) = await crashes.DeviceAsync("dos", files: 6);
        using var _d = device;
        var uploading = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        crashes.Gate = async context =>
        {
            if (context.Request.Method != "PATCH")
                return;
            uploading.TrySetResult();
            await release.Task;
        };
        var command = await QueueRunAsync(device);
        using var first = new Child(device, null, "agent");
        await uploading.Task.WaitAsync(Patience);
        var asked = crashes.Requests.Count(r => r == "POST /connect/token");

        using var second = new Child(device, null, "agent");
        await UntilAsync(() => second.Output.Contains("otra instancia", StringComparison.OrdinalIgnoreCase), "the second to wait");
        var cli = new Cli(device);
        var waiting = cli.RunAsync("run-now", "--wait");
        await using var state = await device.ClientStateAsync();
        await UntilAsync(() => first.Output.Contains("en curso", StringComparison.Ordinal), "the order to be taken");
        Assert.False(waiting.IsCompleted, cli.All);
        release.SetResult();

        Assert.True(await waiting == CliExit.Ok, cli.All);
        await DoneAsync(first, device, command, "two processes");
        Assert.False(second.Exited, second.Output);
        Assert.Equal(asked, crashes.Requests.Count(r => r == "POST /connect/token"));
        Assert.DoesNotContain(await state.GetStatusNotesAsync(Ct), n => n.Key == "relinkRequired");
        await AssertNothingLeftAsync(crashes, device, folder, jobId, "two processes");
    }

    [Fact]
    public async Task A_device_revoked_in_the_middle_of_a_run_stops_without_loops()
    {
        await using var crashes = await Crashes.StartAsync(fixture);
        var (device, deviceId, _, _) = await crashes.DeviceAsync("revocado", files: 12);
        using var _d = device;
        var uploading = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        crashes.Gate = async context =>
        {
            if (context.Request.Method != "PATCH")
                return;
            uploading.TrySetResult();
            await release.Task;
        };
        await QueueRunAsync(device);
        using var agent = new Child(device, null, "agent");
        await uploading.Task.WaitAsync(Patience);

        using var revoked = await SendAsync(crashes.Cloud.Host, HttpMethod.Post, $"/api/devices/{deviceId}/revoke", null, crashes.Cloud.Pwa);
        Assert.True(revoked.IsSuccessStatusCode, revoked.StatusCode.ToString());
        release.SetResult();

        await using var state = await device.ClientStateAsync();
        try
        {
            await UntilNoteAsync(state, "relinkRequired");
        }
        catch (Exception)
        {
            Assert.Fail(agent.Output);
        }

        await Task.Delay(TimeSpan.FromSeconds(1));
        var requests = crashes.Requests.Count;
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.True(requests == crashes.Requests.Count, string.Join('\n', crashes.Requests.Skip(requests)));
        Assert.False(agent.Exited, agent.Output);
        var status = new Cli(device);
        await status.RunAsync("status");
        Assert.Contains("revocado o pendiente", status.All, StringComparison.OrdinalIgnoreCase);
        // A rejected credential says nothing about the files: none of them has been given up.
        Assert.DoesNotContain("rejected:", agent.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wall_clock_that_jumps_three_days_opens_at_most_one_run()
    {
        using var device = new Device();
        var clock = new Jumping();
        await using var server = await Server.StartAsync(fixture, device);
        await using var agent = await Running.StartAsync(device, device.Agent(replace: s => s with { Time = clock }, tune: Quick));
        await FirstRunAsync(agent.State);
        var opened = server.Front.Count("POST", "/api/backup/runs");

        clock.Skew = TimeSpan.FromDays(3);
        // The interval (an hour) has passed by far: the jump is seen, and it is worth one run, not the seventy-two skipped.
        await UntilAsync(() => server.Front.Count("POST", "/api/backup/runs") > opened, "the run of the jump");
        await Task.Delay(TimeSpan.FromSeconds(8));

        Assert.Equal(opened + 1, server.Front.Count("POST", "/api/backup/runs"));
    }

    private sealed class Jumping : TimeProvider
    {
        public TimeSpan Skew;

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Skew;
    }

    /// <summary>A restore that overwrites in place, killed around the replacement of a file.</summary>
    [Theory]
    [InlineData("IFileSystem.CommitTempAsync:before:3")]
    [InlineData("IFileSystem.CommitTempAsync:after:3")]
    public async Task A_restore_that_overwrites_and_is_killed_loses_neither_file_and_leaves_no_partial(string crash)
    {
        await using var crashes = await Crashes.StartAsync(fixture);
        var (device, _, _, _) = await crashes.DeviceAsync("restaurar", files: 5);
        using var _d = device;
        var command = await QueueRunAsync(device);
        using (var agent = new Child(device, null, "agent"))
            await DoneAsync(agent, device, command, "full copy");
        var names = Directory.GetFiles(device.Source).Order(StringComparer.Ordinal).ToList();
        var copied = names.ToDictionary(n => n, File.ReadAllText);
        foreach (var name in names)
            File.WriteAllText(name, "newer " + Path.GetFileName(name));
        string[] restore = ["cli", "restore", "Fotos", "--in-place", "--overwrite"];

        using (var victim = new Child(device, crash, restore))
            await victim.KilledAsync(crash);

        // Neither is lost: a name holds one of its two contents, or what it had is in the trash while the copy takes its place.
        foreach (var name in names)
        {
            var older = "newer " + Path.GetFileName(name);
            if (File.Exists(name))
                Assert.Contains(await File.ReadAllTextAsync(name), new[] { copied[name], older });
            else
                Assert.Contains(older, Contents(device.Home));
        }

        using var again = new Child(device, null, restore);
        Assert.True(await again.ExitAsync() == CliExit.Ok, again.Output);
        Assert.Equal(names, Directory.GetFiles(device.Source, "*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true })
            .Order(StringComparer.Ordinal).ToList());
        foreach (var name in names)
        {
            Assert.Equal(copied[name], await File.ReadAllTextAsync(name));
            Assert.Contains("newer " + Path.GetFileName(name), Contents(device.Home));
        }

        Assert.DoesNotContain(Directory.GetFiles(device.Home, "*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true }),
            f => f.EndsWith(".partial", StringComparison.Ordinal));
    }

    /// <summary>The text of every file of the home of the device, the trash included.</summary>
    private static List<string> Contents(string folder) =>
        [.. Directory.GetFiles(folder, "*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true })
            .Where(f => new FileInfo(f).Length < 100).Select(File.ReadAllText)];

    /// <summary>The death points are of the test assembly only: the published agent has nothing that reads them.</summary>
    [Fact]
    public void The_agent_binaries_know_nothing_of_the_death_points()
    {
        var folder = Path.GetDirectoryName(AgentDll())!;
        var binaries = Directory.GetFiles(folder, "*.dll").Where(f => Path.GetFileName(f).StartsWith("devicecloud-agent", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(f).StartsWith("DeviceCloud.Agent", StringComparison.Ordinal)
            || Path.GetFileName(f) == "DeviceCloud.Client.dll").ToList();
        Assert.True(binaries.Count >= 4, string.Join(',', binaries));
        foreach (var binary in binaries)
        {
            var bytes = File.ReadAllBytes(binary);
            foreach (var needle in (byte[][])[Encoding.Unicode.GetBytes(CrashHarness.Variable), Encoding.UTF8.GetBytes(CrashHarness.Variable)])
                Assert.True(bytes.AsSpan().IndexOf(needle) < 0, binary);
        }
    }
}

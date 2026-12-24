using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeviceCloud.Agent.E2E;

/// <summary>The PC of one scenario: its own <c>XDG_*</c> folders, its sources and the published agent.</summary>
public sealed class Pc : IAsyncDisposable
{
    private readonly ServerFixture _server;
    private readonly string _name;
    private readonly Dictionary<string, string> _env;

    private Pc(ServerFixture server, Api user, string name)
    {
        _server = server;
        User = user;
        _name = name;
        Home = Directory.CreateDirectory(Path.Combine(Host.Volume, $"dc-pc-{Guid.NewGuid():N}")).FullName;
        _env = new Dictionary<string, string>
        {
            ["HOME"] = Home,
            ["XDG_CONFIG_HOME"] = Path.Combine(Home, "config"),
            ["XDG_STATE_HOME"] = Path.Combine(Home, "state"),
            ["XDG_DATA_HOME"] = Path.Combine(Home, "data"),
        };
    }

    public string Home { get; }

    public Api User { get; }

    public Guid DeviceId { get; private set; }

    public Guid DeviceRoot { get; private set; }

    /// <summary>A new user whose PC is linked to <paramref name="url"/> (the server, by default).</summary>
    public static async Task<Pc> LinkedAsync(ServerFixture server, string name, string? url = null)
    {
        var pc = new Pc(server, await server.CreateUserAsync(name), name);
        await pc.LinkAsync(url: url);
        var devices = await pc.User.GetAsync("/api/devices");
        pc.DeviceId = devices.EnumerateArray().Single().GetProperty("id").GetGuid();
        var spaces = await pc.User.GetAsync("/api/spaces");
        foreach (var space in (spaces.ValueKind == JsonValueKind.Array ? spaces : spaces.GetProperty("items")).EnumerateArray())
            foreach (var child in await pc.User.ChildrenAsync(space.GetProperty("rootNodeId").GetGuid()))
                if (child.TryGetProperty("deviceId", out var id) && id.ValueKind == JsonValueKind.String && id.GetGuid() == pc.DeviceId)
                    pc.DeviceRoot = child.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, pc.DeviceRoot);
        return pc;
    }

    /// <summary><c>link</c> with a new code, given on standard input; a relink code when <paramref name="relink"/> is set.</summary>
    public async Task LinkAsync(Guid? relink = null, string? url = null)
    {
        var code = await User.PostAsync("/api/devices/link-codes", new { deviceId = relink });
        await RunAsync(0, code.GetProperty("code").GetString(), "link", url ?? _server.Url, "--name", _name);
    }

    /// <summary>A propagating Job every 15 minutes over <paramref name="source"/>.</summary>
    public async Task<Guid> CreateJobAsync(string name, string source, Guid? target = null)
    {
        var job = await User.PostAsync("/api/backup/jobs", new
        {
            deviceId = DeviceId, name, targetFolderId = target ?? DeviceRoot,
            sources = new[] { new { name, clientPath = source } },
            schedule = new { kind = "interval", intervalMinutes = 15, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "propagate",
        });
        return job.GetProperty("id").GetGuid();
    }

    /// <summary>A source folder with <paramref name="files"/> small files of different content, in two levels.</summary>
    public string Source(string name, int files)
    {
        var source = Directory.CreateDirectory(Path.Combine(Home, name)).FullName;
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        for (var i = 0; i < files; i++)
            File.WriteAllText(Path.Combine(source, i % 2 == 0 ? "" : "sub", $"f{i:000}.txt"), $"{name} file {i} {Guid.NewGuid()}");
        return source;
    }

    public static SortedDictionary<string, string> Tree(string folder) => new(
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(
            f => Path.GetRelativePath(folder, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))),
        StringComparer.Ordinal);

    public Task<string> RunNowAsync(int exit = 0) => RunAsync(exit, null, "run-now", "--wait");

    /// <summary>Runs the published agent and demands <paramref name="exit"/> (<c>CliExit</c>).</summary>
    public async Task<string> RunAsync(int exit, string? input, params string[] args)
    {
        var (code, output) = await Host.RunAsync(_server.AgentPath, Allowed(args), input, _env, Home);
        await File.AppendAllTextAsync(Path.Combine(Host.Logs, $"agent-{_name}.log"),
            Host.Redact($"$ {string.Join(' ', args)} -> {code}\n{output}\n"));
        Assert.True(code == exit, $"{string.Join(' ', args)} exited {code}, expected {exit}:\n{output}");
        return output;
    }

    public void Environment(string name, string value) => _env[name] = value;

    /// <summary>Like <see cref="RunAsync"/> without demanding an exit code.</summary>
    public Task<(int Exit, string Output)> RunRawAsync(params string[] args) => Host.RunAsync(_server.AgentPath, Allowed(args), null, _env, Home);

    public Task<(int Exit, string Output)> RunWithInputAsync(string input, params string[] args) =>
        Host.RunAsync(_server.AgentPath, Allowed(args), input, _env, Home);

    /// <summary>Starts the published agent and leaves it running; the caller stops it.</summary>
    public Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(_server.AgentPath) { WorkingDirectory = Home, RedirectStandardInput = true };
        foreach (var arg in Allowed(args))
            start.ArgumentList.Add(arg);
        foreach (var (key, value) in _env)
            start.Environment[key] = value;
        return Process.Start(start)!;
    }

    // The agent refuses to run as root unless told otherwise.
    private static string[] Allowed(string[] args) =>
        System.Environment.UserName == "root" ? [.. args, "--allow-privileged"] : args;

    /// <summary>The Runs of a Job, the latest first.</summary>
    public async Task<List<JsonElement>> RunsAsync(Guid job) =>
        [.. (await User.GetAsync($"/api/backup/jobs/{job}/runs")).GetProperty("items").EnumerateArray()
            .OrderByDescending(r => r.GetProperty("startedAt").GetDateTimeOffset())];

    public async Task<int> LastStatAsync(Guid job, string name) => (await RunsAsync(job))[0].GetProperty("stats").GetProperty(name).GetInt32();

    public ValueTask DisposeAsync()
    {
        // Only the logs of the agent: the state folder holds its credential.
        var logs = Path.Combine(_env["XDG_STATE_HOME"], "devicecloud-agent", "logs");
        foreach (var log in Directory.Exists(logs) ? Directory.GetFiles(logs) : [])
            File.AppendAllText(Path.Combine(Host.Logs, $"agent-{_name}-{Path.GetFileName(log)}"), Host.Redact(File.ReadAllText(log)));
        Directory.Delete(Home, recursive: true);
        return ValueTask.CompletedTask;
    }
}

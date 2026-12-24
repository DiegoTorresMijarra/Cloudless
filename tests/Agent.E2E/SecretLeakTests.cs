using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace DeviceCloud.Agent.E2E;

/// <summary>
/// Issue 0215: a whole session of the published agent leaves no secret anywhere but the refresh token in its credential file. The
/// secrets are the real ones, taken from the traffic.
/// </summary>
public sealed partial class AgentScenarios
{
    [Fact]
    public async Task A_whole_session_leaves_no_secret_outside_the_credential_file()
    {
        using var proxy = new ProtocolProxy(server.Url);
        await using var pc = await Pc.LinkedAsync(server, "leaks", proxy.Url);
        var docs = pc.Source("Docs", 6);
        await pc.CreateJobAsync("Docs", docs);
        var output = new StringBuilder();

        output.Append(await pc.RunNowAsync());
        output.Append(await pc.RunAsync(0, null, "restore", "Docs", "--to", "./r"));
        output.Append(await pc.RunAsync(0, null, "status", "--json"));
        proxy.Echo = true;
        File.WriteAllText(Path.Combine(docs, "new.txt"), "forces an upload");
        var failed = await pc.RunRawAsync("run-now", "--wait");
        Assert.NotEqual(0, failed.Exit);
        // The error really came from the server that reflects the request.
        Assert.Contains(proxy.Traffic, t => t.StartsWith("REFLECTED ", StringComparison.Ordinal));
        output.Append(failed.Output);
        output.Append((await pc.RunRawAsync("status")).Output);
        proxy.Echo = false;

        var secrets = Secrets(proxy);
        Assert.Contains(secrets, s => s.Kind == "code");
        Assert.True(secrets.Count(s => s.Kind == "refresh") >= 2, "no rotation was seen");
        Assert.Contains(secrets, s => s.Kind == "access");

        using (var daemon = pc.Start("run", "--background"))
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(8));
                Assert.False(daemon.HasExited, "the agent did not stay running");
                secrets = Secrets(proxy);
                foreach (var file in new[] { "cmdline", "environ" })
                    Assert.Empty(Found(File.ReadAllBytes($"/proc/{daemon.Id}/{file}"), secrets));
                Assert.Contains("run", Encoding.UTF8.GetString(File.ReadAllBytes($"/proc/{daemon.Id}/cmdline")));
                AssertFiles(pc, secrets);
            }
            finally
            {
                daemon.Kill(entireProcessTree: true);
                await daemon.WaitForExitAsync();
            }
        }

        secrets = Secrets(proxy);
        AssertFiles(pc, secrets);
        Assert.Empty(Found(Encoding.UTF8.GetBytes(output.ToString()), secrets));

        // Positive control: the same search finds a secret planted in every kind of place.
        var token = secrets.First(s => s.Kind == "access");
        var state = Path.Combine(pc.Home, "state", "devicecloud-agent");
        var log = Directory.GetFiles(Path.Combine(state, "logs"))[0];
        File.AppendAllText(log, token.Value);
        var database = Path.Combine(state, "state.db");
        var (code, python) = await Host.RunAsync("python3", ["-I", "-c",
            "import sqlite3,sys\nc=sqlite3.connect(sys.argv[1])\nc.execute('create table planted(x blob)')\n"
            + "c.execute('insert into planted values(?)',(b'\\x00\\xff'+sys.stdin.readline().strip().encode('utf-16-le')+b'\\x00',))\nc.commit()",
            database], input: token.Value);
        Assert.True(code == 0, python);
        var found = Files(pc).Where(f => Found(File.ReadAllBytes(f), secrets).Count > 0).Select(f => Path.GetFileName(f)).ToList();
        Assert.Contains(Path.GetFileName(log), found);
        Assert.Contains(found, f => f.StartsWith("state.db", StringComparison.Ordinal));
        Assert.NotEmpty(Found(Encoding.UTF8.GetBytes(output + token.Value), secrets));
        using var planted = Process.Start(new ProcessStartInfo("sleep", ["30"]) { Environment = { ["PLANTED"] = token.Value } })!;
        try
        {
            // Right after the start the kernel may still show an empty environment.
            var limit = Stopwatch.StartNew();
            byte[] environment;
            while ((environment = File.ReadAllBytes($"/proc/{planted.Id}/environ")).Length == 0 && limit.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(20);
            Assert.NotEmpty(Found(environment, secrets));
        }
        finally
        {
            planted.Kill();
        }
    }

    [Fact]
    public async Task The_password_of_a_proxy_is_never_printed_or_logged()
    {
        const string password = "Pr0xy-Passw0rd-7c1e";
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var serving = AnswerAsync(listener, seen);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var pc = await Pc.LinkedAsync(server, "proxy");
        var proxy = $"http://someone:{password}@127.0.0.1:{port}";
        foreach (var name in new[] { "HTTPS_PROXY", "https_proxy" })
            pc.Environment(name, proxy);
        foreach (var name in new[] { "NO_PROXY", "no_proxy" })
            pc.Environment(name, "");

        var viaProxy = await pc.RunWithInputAsync("ABCD-EFGH-JKMN", "link", "https://nas.devicecloud.invalid", "--name", "other", "--relink");
        var inUrl = await pc.RunWithInputAsync("ABCD-EFGH-JKMN", "link", $"https://someone:{password}@nas.devicecloud.invalid", "--name", "other");
        listener.Stop();
        await serving;

        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"someone:{password}"));
        Assert.True(!seen.IsEmpty, $"the proxy saw nothing:\n{viaProxy.Output}");
        Assert.Contains(seen, request => request.Contains(basic, StringComparison.Ordinal));
        Assert.NotEqual(0, viaProxy.Exit);
        Assert.NotEqual(0, inUrl.Exit);
        (string Kind, string Value)[] secrets = [("password", password), ("basic", basic)];
        Assert.Empty(Found(Encoding.UTF8.GetBytes(viaProxy.Output + inUrl.Output), secrets));
        AssertFiles(pc, secrets);
    }

    private static async Task AnswerAsync(TcpListener listener, System.Collections.Concurrent.ConcurrentQueue<string> seen)
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var buffer = new byte[8192];
                while (await stream.ReadAsync(buffer) is var read and > 0)
                {
                    var request = Encoding.ASCII.GetString(buffer, 0, read);
                    seen.Enqueue(request);
                    var answer = request.Contains("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
                        ? "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                        : "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"p\"\r\nContent-Length: 0\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
                    if (answer.Contains("502", StringComparison.Ordinal))
                        break;
                }
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException or InvalidOperationException)
        {
        }
    }

    private static List<(string Kind, string Value)> Secrets(ProtocolProxy proxy)
    {
        var traffic = string.Join('\n', proxy.Traffic);
        IEnumerable<(string, string)> Match(string kind, string pattern) =>
            Regex.Matches(traffic, pattern).Select(m => (kind, Uri.UnescapeDataString(m.Groups[1].Value)));
        return [.. Match("code", "link_code=([^&\\s]+)")
            .Concat(Match("refresh", "refresh_token=([^&\\s]+)"))
            .Concat(Match("refresh", "\"refresh_token\"\\s*:\\s*\"([^\"]+)\""))
            .Concat(Match("access", "\"access_token\"\\s*:\\s*\"([^\"]+)\""))
            .Concat(Match("access", "Authorization: Bearer (\\S+)"))
            .Distinct()];
    }

    private static List<string> Found(byte[] content, IEnumerable<(string Kind, string Value)> secrets) =>
        [.. secrets.Where(s => Pieces(s.Value).Any(piece => content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(piece)) >= 0
            || content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(piece)) >= 0)).Select(s => s.Kind)];

    // A long token may be split by the pages of the database, and tokens share their header: the middle and the end are searched.
    private static string[] Pieces(string secret) =>
        secret.Length <= 80 ? [secret] : [secret.Substring(secret.Length / 2, 40), secret[^40..]];

    private static IEnumerable<string> Files(Pc pc) => // The lock of the instance is empty and cannot be opened while the agent holds it.
        Directory.EnumerateFiles(pc.Home, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "agent.lock");

    private static void AssertFiles(Pc pc, IReadOnlyCollection<(string Kind, string Value)> secrets)
    {
        var leaks = Files(pc).Select(f => (File: Path.GetRelativePath(pc.Home, f), Kinds: Found(File.ReadAllBytes(f), secrets).Distinct().ToList()))
            .Where(f => f.Kinds.Count > 0).ToList();
        // The refresh token in its credential file is the only secret at rest.
        Assert.All(leaks, leak => Assert.True(
            Path.GetFileName(leak.File).StartsWith("credential", StringComparison.Ordinal) && leak.Kinds is ["refresh"],
            $"{leak.File} holds {string.Join(", ", leak.Kinds)}"));
    }
}

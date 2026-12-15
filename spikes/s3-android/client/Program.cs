// Spike S3 (issue 0005): console around TusSimClient.
// Usage: S3.TusSim --server http://host:8080 --dir ./testdata [--chunk-mib 8] [--cut-every-mib 0] [--retry-delay-s 1] [--limit-mib-s 0]
//                  [--reset] [--no-verify] [--out result.json]
using System.Net.Http.Json;
using System.Text.Json;
using S3.TusSim;

var a = args.Select((v, i) => (v, i)).Where(t => t.v.StartsWith("--")).ToDictionary(t => t.v, t => t.i + 1 < args.Length && !args[t.i + 1].StartsWith("--") ? args[t.i + 1] : "true");
if (a.ContainsKey("--help") || !a.TryGetValue("--server", out var server) || !a.TryGetValue("--dir", out var dir))
{
    Console.Error.WriteLine("Usage: S3.TusSim --server http://host:8080 --dir ./testdata [--chunk-mib 8] [--cut-every-mib 0] [--retry-delay-s 1] [--limit-mib-s 0] [--reset] [--no-verify] [--out result.json]");
    return a.ContainsKey("--help") ? 0 : 1;
}

var uri = new Uri(server);
using var http = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(60) };
var opts = new TusSimOptions(uri,
    ChunkBytes: (int)(double.Parse(a.GetValueOrDefault("--chunk-mib", "8")) * 1048576),
    CutEveryBytes: (long)(double.Parse(a.GetValueOrDefault("--cut-every-mib", "0")) * 1048576),
    RetryDelay: TimeSpan.FromSeconds(double.Parse(a.GetValueOrDefault("--retry-delay-s", "1"))),
    RateLimitBytesPerSecond: (long)(double.Parse(a.GetValueOrDefault("--limit-mib-s", "0")) * 1048576));

if (a.ContainsKey("--reset")) (await http.PostAsync("/reset", null)).EnsureSuccessStatusCode();
var metrics = await new TusSimClient(http, opts).UploadDirectoryAsync(dir);

object? verify = null;
if (!a.ContainsKey("--no-verify") && File.Exists(Path.Combine(dir, "MANIFEST.sha256")))
{
    var r = await http.PostAsync("/verify", new StringContent(File.ReadAllText(Path.Combine(dir, "MANIFEST.sha256"))));
    verify = await r.Content.ReadFromJsonAsync<JsonElement>();
}
var stats = await http.GetFromJsonAsync<JsonElement>("/stats");
var json = JsonSerializer.Serialize(new
{
    metrics = new { metrics.Files, metrics.FilesCompleted, metrics.FilesRejected, metrics.Cuts, metrics.Resumptions, metrics.FileBytes, metrics.BytesOnWire, metrics.BytesRetransmitted, seconds = metrics.Elapsed.TotalSeconds, throughputMiBPerSecond = metrics.ThroughputMiBPerSecond },
    verify, serverStats = stats,
}, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine(json);
if (a.TryGetValue("--out", out var outPath)) File.WriteAllText(outPath, json);
return metrics.FilesCompleted == metrics.Files ? 0 : 2;

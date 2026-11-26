using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace S1.BlobStore.Harness;

/// <summary>Thin wrapper over the docker CLI (stats, kill, image inspect).</summary>
public static class Docker
{
    public static async Task<string> RunAsync(params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo("docker", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("Could not start the docker CLI.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"docker {string.Join(' ', args)} failed ({process.ExitCode}): {await stderr}");
        return await stdout;
    }

    public static StatsSample ParseStats(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var cpu = doc.RootElement.GetProperty("CPUPerc").GetString()!.TrimEnd('%');
        var mem = doc.RootElement.GetProperty("MemUsage").GetString()!.Split('/')[0].Trim();
        return new StatsSample(ParseMiB(mem), double.Parse(cpu, CultureInfo.InvariantCulture));
    }

    public static Task KillAsync(string containerId) => RunAsync("kill", "-s", "KILL", containerId);

    public static async Task<ImageInfo> InspectImageAsync(string image)
    {
        var json = await RunAsync("image", "inspect", image);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement[0];
        string[] Strings(string name) =>
            root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];
        return new ImageInfo(
            image,
            root.GetProperty("Id").GetString()!,
            Strings("RepoDigests"),
            Strings("RepoTags"),
            root.TryGetProperty("Created", out var created) ? created.GetString() : null);
    }

    private static double ParseMiB(string value)
    {
        var m = Regex.Match(value, @"^([\d.]+)\s*([KMG]i?B|B)$", RegexOptions.IgnoreCase);
        if (!m.Success)
            throw new FormatException($"Cannot parse docker memory usage '{value}'.");
        var n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return m.Groups[2].Value.ToLowerInvariant() switch
        {
            "b" => n / 1024 / 1024,
            "kib" or "kb" => n / 1024,
            "mib" or "mb" => n,
            "gib" or "gb" => n * 1024,
            _ => throw new FormatException(value),
        };
    }
}

public sealed record StatsSample(double RamMiB, double CpuPercent);

public sealed record ImageInfo(string Reference, string Id, string[] RepoDigests, string[] RepoTags, string? Created);

public sealed record StatsSummary(int Samples, double RamMiBAvg, double RamMiBPeak, double CpuPercentAvg, double CpuPercentPeak);

/// <summary>Samples <c>docker stats</c> (one streaming CLI process, about one line per second) until stopped.</summary>
public sealed class StatsSampler : IAsyncDisposable
{
    private readonly List<StatsSample> _samples = [];
    private readonly Process _process;
    private readonly Task _reader;

    public StatsSampler(string containerId)
    {
        _process = Process.Start(new ProcessStartInfo("docker", ["stats", "--format", "{{json .}}", containerId])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("Could not start docker stats.");
        _reader = Task.Run(async () =>
        {
            string? line;
            while ((line = await _process.StandardOutput.ReadLineAsync()) is not null)
            {
                try
                {
                    // docker stats redraws the screen even when piped: strip the ANSI escape codes around the JSON.
                    var start = line.IndexOf('{');
                    var end = line.LastIndexOf('}');
                    if (start < 0 || end < start)
                        continue;
                    var sample = Docker.ParseStats(line[start..(end + 1)]);
                    lock (_samples)
                        _samples.Add(sample);
                }
                catch (Exception)
                {
                    // A line that does not parse is skipped; an empty series is reported as such.
                }
            }
        });
    }

    public async Task<StatsSummary> StopAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
            await _process.WaitForExitAsync();
        }

        await _reader;
        lock (_samples)
            return _samples.Count == 0
                ? new StatsSummary(0, 0, 0, 0, 0)
                : new StatsSummary(
                    _samples.Count,
                    Math.Round(_samples.Average(s => s.RamMiB), 1),
                    Math.Round(_samples.Max(s => s.RamMiB), 1),
                    Math.Round(_samples.Average(s => s.CpuPercent), 1),
                    Math.Round(_samples.Max(s => s.CpuPercent), 1));
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _process.Dispose();
    }
}

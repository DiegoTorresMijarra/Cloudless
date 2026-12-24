using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace DeviceCloud.Agent.E2E;

/// <summary>Where the suite runs: repository, scratch space, UUID volume and processes.</summary>
public static class Host
{
    public static string Repository { get; } = FindRepository();

    /// <summary>Folder for the sources of the scenarios (<c>DC_E2E_VOLUME</c>, otherwise the temporary folder).</summary>
    public static string Volume { get; } = Environment.GetEnvironmentVariable("DC_E2E_VOLUME") is { Length: > 0 } v ? v : Path.GetTempPath();

    public static string Logs { get; } = Environment.GetEnvironmentVariable("DC_E2E_LOGS") is { Length: > 0 } l
        ? l : Path.Combine(Path.GetTempPath(), "dc-e2e-logs");

    /// <summary>True when CI demands that no scenario is skipped for lack of a volume with UUID.</summary>
    public static bool UuidRequired { get; } = Environment.GetEnvironmentVariable("DC_E2E_REQUIRE_UUID") == "1";

    public static async Task<(int Exit, string Output)> RunAsync(
        string file, IEnumerable<string> args, string? input = null, IReadOnlyDictionary<string, string>? env = null,
        string? cwd = null, TimeSpan? timeout = null)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = cwd ?? Repository,
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        foreach (var (key, value) in env ?? new Dictionary<string, string>())
            start.Environment[key] = value;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null)
            await process.StandardInput.WriteLineAsync(input);
        process.StandardInput.Close();
        using var limit = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{Path.GetFileName(file)} {string.Join(' ', start.ArgumentList)} did not finish");
        }

        return (process.ExitCode, await output + await error);
    }

    /// <summary>Removes the one-use codes before anything reaches a log that CI publishes.</summary>
    public static string Redact(string text) => Regex.Replace(text, "[0-9A-Z]{4}-[0-9A-Z]{4}(-[0-9A-Z]{4})?(?![0-9a-z-])", "****");

    /// <summary>Whether the volume of <see cref="Volume"/> has a link in <c>/dev/disk/by-uuid</c>, which is what the agent reads.</summary>
    public static bool HasUuid()
    {
        const string byUuid = "/dev/disk/by-uuid";
        if (!Directory.Exists(byUuid))
            return false;
        var device = Stat("%d", Volume);
        return Directory.EnumerateFileSystemEntries(byUuid).Any(link => Stat("%r", link) == device);
    }

    private static string Stat(string format, string path)
    {
        using var process = Process.Start(new ProcessStartInfo("stat", ["-L", "-c", format, path]) { RedirectStandardOutput = true })!;
        var text = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return text;
    }

    public static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "DeviceCloud.slnx")))
                return directory.FullName;
        throw new InvalidOperationException("DeviceCloud.slnx not found");
    }
}

/// <summary>A scenario that needs the baseline of the sources, so a volume with UUID: skipped with its reason unless CI demands it.</summary>
public sealed class UuidFactAttribute : FactAttribute
{
    public UuidFactAttribute()
    {
        if (!Host.UuidRequired && !Host.HasUuid())
            Skip = "The volume of DC_E2E_VOLUME has no link in /dev/disk/by-uuid, so the agent never propagates deletions; "
                + "mandatory in the CI job agent-e2e (DC_E2E_REQUIRE_UUID=1).";
    }
}

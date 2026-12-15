using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace S3.Spike.Tests;

/// <summary>
/// Publishes the tus test server and runs it in an aspnet container (the published output is bind-mounted, so no
/// restore or SDK download happens inside Docker). One container per test class; /reset between tests.
/// </summary>
public sealed class ServerFixture : IAsyncLifetime
{
    private readonly string _publishDir = Path.Combine(Path.GetTempPath(), "s3-tus-publish-" + Guid.NewGuid().ToString("N"));
    private IContainer? _container;

    public HttpClient Http { get; private set; } = null!;
    public Uri BaseUri { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var root = FindRepositoryRoot();
        var psi = new ProcessStartInfo("dotnet", $"publish \"{Path.Combine(root, "spikes/s3-android/server")}\" -c Release -o \"{_publishDir}\" --nologo -v q")
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using (var p = Process.Start(psi)!)
        {
            var output = await p.StandardOutput.ReadToEndAsync() + await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new InvalidOperationException("publish failed: " + output);
        }

        _container = new ContainerBuilder("mcr.microsoft.com/dotnet/aspnet:10.0")
            .WithBindMount(_publishDir, "/app", DotNet.Testcontainers.Configurations.AccessMode.ReadOnly)
            .WithWorkingDirectory("/app")
            .WithEntrypoint("dotnet", "/app/S3.TusServer.dll")
            .WithEnvironment("ASPNETCORE_URLS", "http://0.0.0.0:8080")
            .WithEnvironment("SPIKE_DATA", "/data")
            .WithPortBinding(8080, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath("/health")))
            .Build();
        await _container.StartAsync();
        BaseUri = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(8080)}");
        Http = new HttpClient { BaseAddress = BaseUri, Timeout = TimeSpan.FromMinutes(10) };
    }

    public async Task DisposeAsync()
    {
        Http?.Dispose();
        if (_container is not null) await _container.DisposeAsync();
        try { Directory.Delete(_publishDir, true); } catch (IOException) { }
    }

    public async Task ResetAsync() => (await Http.PostAsync("/reset", null)).EnsureSuccessStatusCode();

    public async Task<VerifyReport> VerifyAsync(string manifest)
    {
        var response = await Http.PostAsync("/verify", new StringContent(manifest));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<VerifyReport>(new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;
    }

    public async Task<ServerStats> StatsAsync() =>
        (await Http.GetFromJsonAsync<ServerStats>("/stats", new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeviceCloud.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("DeviceCloud.slnx not found");
    }
}

public sealed record VerifyReport(int Expected, int Ok, int Different, int Missing, int Extra, string[] DifferentPaths);

public sealed record ServerStats(long PatchRequests, long BytesReceived, int Completed, int Rejected, long HashMilliseconds);

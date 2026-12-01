using System.Diagnostics;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>
/// One image build and one container for all the smoke tests (shared through IClassFixture): the image is built from
/// the server Dockerfile and started like the compose service does (read-only root file system, tmpfs for /tmp).
/// The image is built with the docker CLI because BuildKit named contexts are not available through the Docker API.
/// Behind a TLS-inspecting proxy set EXTRA_CA_DIR to a directory with the proxy CA (*.crt).
/// </summary>
public sealed class ServerImageFixture : IAsyncLifetime
{
    public const string Image = "devicecloud-server:smoke-test";

    public IContainer Container { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var root = FindRepoRoot();
        var args = new List<string> { "build", "-q", "-f", "src/Server/DeviceCloud.Host/Dockerfile", "--build-arg", "VERSION=0.0.0-smoke", "-t", Image };
        if (Environment.GetEnvironmentVariable("EXTRA_CA_DIR") is { Length: > 0 } ca)
            args.AddRange(["--build-context", $"extra-ca={ca}"]);
        args.Add(".");

        var psi = new ProcessStartInfo("docker") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi)!;
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, "docker build failed: " + await stderr);

        Container = new ContainerBuilder(Image)
            .WithPortBinding(8080, true)
            .WithCreateParameterModifier(p => p.HostConfig!.ReadonlyRootfs = true)
            .WithTmpfsMount("/tmp")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath("/health")))
            .Build();
        await Container.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (Container is not null)
            await Container.DisposeAsync();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeviceCloud.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("DeviceCloud.slnx not found");
    }
}

/// <summary>Issue 0012 smoke test of the built server image.</summary>
public sealed class ServerImageSmokeTests(ServerImageFixture fixture) : IClassFixture<ServerImageFixture>
{
    private IContainer Container => fixture.Container;

    [Fact]
    public async Task Health_answers_200_from_the_built_image()
    {
        using var http = new HttpClient();
        var response = await http.GetAsync($"http://{Container.Hostname}:{Container.GetMappedPublicPort(8080)}/health");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Runs_as_non_root_and_cannot_write_outside_the_volumes()
    {
        var uid = await Container.ExecAsync(["id", "-u"]);
        Assert.NotEqual("0", uid.Stdout.Trim());

        var writeApp = await Container.ExecAsync(["touch", "/app/should-fail"]);
        Assert.NotEqual(0, writeApp.ExitCode);

        var writeTmp = await Container.ExecAsync(["touch", "/tmp/ok"]);
        Assert.Equal(0, writeTmp.ExitCode);
    }

    // Issue 0035 (Q30): the image builds the PWA and the Host serves it on the same origin, with the CSP of pwa.md section 12.
    [Theory]
    [InlineData("/")]
    [InlineData("/login")]
    [InlineData("/auth/callback")]
    public async Task Serves_the_PWA_with_the_CSP(string path)
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync($"http://{Container.Hostname}:{Container.GetMappedPublicPort(8080)}{path}");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<app-root", await response.Content.ReadAsStringAsync());
        Assert.Equal(PwaHostingTests.Csp, string.Join(", ", response.Headers.GetValues("Content-Security-Policy")));
    }

    [Fact]
    public async Task Serves_the_service_worker_without_cache()
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync($"http://{Container.Hostname}:{Container.GetMappedPublicPort(8080)}/ngsw-worker.js");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public void Image_carries_the_OCI_labels()
    {
        var psi = new ProcessStartInfo("docker", $"inspect -f \"{{{{index .Config.Labels \\\"org.opencontainers.image.version\\\"}}}}\" {ServerImageFixture.Image}")
        { RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        Assert.Equal("0.0.0-smoke", p.StandardOutput.ReadToEnd().Trim());
        p.WaitForExit();
    }
}

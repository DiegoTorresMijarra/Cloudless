using System.Diagnostics;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Xunit;

namespace DeviceCloud.Integration.Tests;

/// <summary>
/// Issue 0012 smoke test: builds the server image from its Dockerfile, starts it like the compose service does
/// (read-only root file system, tmpfs for /tmp) and checks /health, the non-root user and the read-only file system.
/// The image is built with the docker CLI because BuildKit named contexts are not available through the Docker API.
/// Behind a TLS-inspecting proxy set EXTRA_CA_DIR to a directory with the proxy CA (*.crt).
/// </summary>
public sealed class ServerImageSmokeTests : IAsyncLifetime
{
    private const string Image = "devicecloud-server:smoke-test";
    private IContainer? _container;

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

        _container = new ContainerBuilder(Image)
            .WithPortBinding(8080, true)
            .WithCreateParameterModifier(p => p.HostConfig!.ReadonlyRootfs = true)
            .WithTmpfsMount("/tmp")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath("/health")))
            .Build();
        await _container.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    [Fact]
    public async Task Health_answers_200_from_the_built_image()
    {
        using var http = new HttpClient();
        var response = await http.GetAsync($"http://{_container!.Hostname}:{_container.GetMappedPublicPort(8080)}/health");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Runs_as_non_root_and_cannot_write_outside_the_volumes()
    {
        var uid = await _container!.ExecAsync(["id", "-u"]);
        Assert.NotEqual("0", uid.Stdout.Trim());

        var writeApp = await _container.ExecAsync(["touch", "/app/should-fail"]);
        Assert.NotEqual(0, writeApp.ExitCode);

        var writeTmp = await _container.ExecAsync(["touch", "/tmp/ok"]);
        Assert.Equal(0, writeTmp.ExitCode);
    }

    [Fact]
    public void Image_carries_the_OCI_labels()
    {
        var psi = new ProcessStartInfo("docker", $"inspect -f \"{{{{index .Config.Labels \\\"org.opencontainers.image.version\\\"}}}}\" {Image}")
        { RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        Assert.Equal("0.0.0-smoke", p.StandardOutput.ReadToEnd().Trim());
        p.WaitForExit();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeviceCloud.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("DeviceCloud.slnx not found");
    }
}

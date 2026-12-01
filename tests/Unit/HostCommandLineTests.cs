using DeviceCloud.Host.CommandLine;
using Xunit;

namespace DeviceCloud.Unit.Tests;

/// <summary>Issue 0040: the command-line mode of the Host recognises its commands and rejects bad usage before composing anything.</summary>
public sealed class HostCommandLineTests
{
    private sealed class CapturingOutput : IHostCommandOutput
    {
        public List<string> Results { get; } = [];
        public List<string> Errors { get; } = [];
        public void WriteResult(string text) => Results.Add(text);
        public void WriteError(string text) => Errors.Add(text);
    }

    [Theory]
    [InlineData(new[] { "identity", "recover", "--user", "admin" }, true)]
    [InlineData(new[] { "keyring", "create-certificate" }, true)]
    [InlineData(new[] { "help" }, true)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--urls", "http://+:8080" }, false)]
    [InlineData(new[] { "--environment=Development" }, false)]
    public void Only_arguments_that_start_with_a_word_select_the_command_mode(string[] args, bool expected) =>
        Assert.Equal(expected, HostCommandLine.IsCommand(args));

    [Theory]
    [InlineData("identity")]
    [InlineData("identity", "nope")]
    [InlineData("nope", "recover")]
    public async Task An_unknown_command_exits_with_the_usage_code_and_lists_the_commands(params string[] args)
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(args, output);

        Assert.Equal(HostCommandLine.UsageError, exit);
        Assert.Empty(output.Results);
        Assert.Contains(output.Errors, e => e.Contains("identity recover --user <nombre>"));
    }

    [Theory]
    [InlineData("identity", "recover")]
    [InlineData("identity", "recover", "--user")]
    [InlineData("identity", "recover", "--user", "admin", "--user", "otro")]
    [InlineData("identity", "recover", "--user", "admin", "--colour", "red")]
    [InlineData("identity", "recover", "admin")]
    [InlineData("identity", "recover", "--user", "admin", "--public-url")]
    public async Task Bad_arguments_of_identity_recover_exit_with_the_usage_code(params string[] args)
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(args, output);

        Assert.Equal(HostCommandLine.UsageError, exit);
        Assert.Empty(output.Results);
        Assert.NotEmpty(output.Errors);
    }

    [Fact]
    public async Task Help_lists_the_commands_and_succeeds()
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(["help"], output);

        Assert.Equal(0, exit);
        Assert.Contains(output.Results, r => r.Contains("identity recover --user <nombre> [--public-url <url>]"));
    }

    [Fact]
    public async Task Without_a_database_identity_recover_fails_with_a_clear_message()
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(["identity", "recover", "--user", "admin"], output,
            builder => builder.Configuration["ConnectionStrings:DeviceCloud"] = "");

        Assert.Equal(HostCommandLine.Failure, exit);
        Assert.Contains(output.Errors, e => e.Contains("ConnectionStrings:DeviceCloud"));
    }

    // Issue 0448: keyring create-certificate
    [Fact]
    public async Task Help_lists_keyring_create_certificate()
    {
        var output = new CapturingOutput();

        await HostCommandLine.RunAsync(["help"], output);

        Assert.Contains(output.Results, r => r.Contains("keyring create-certificate --out <ruta>"));
    }

    [Theory]
    [InlineData("keyring", "create-certificate")]
    [InlineData("keyring", "create-certificate", "--out")]
    [InlineData("keyring", "create-certificate", "/tmp/x.pfx")]
    public async Task Bad_arguments_of_keyring_create_certificate_exit_with_the_usage_code(params string[] args)
    {
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(args, output);

        Assert.Equal(HostCommandLine.UsageError, exit);
        Assert.Empty(output.Results);
    }

    // Escenario: generar el certificado en la instalación (salida de la orden)
    [Fact]
    public async Task Create_certificate_writes_the_pfx_and_prints_both_fingerprints_and_the_copy_advice_without_a_database()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "dataprotection.pfx");
        var output = new CapturingOutput();

        // No connection string, no certificate: the command needs neither.
        var exit = await HostCommandLine.RunAsync(["keyring", "create-certificate", "--out", path], output,
            builder => builder.Configuration["ConnectionStrings:DeviceCloud"] = "");

        Assert.Equal(HostCommandLine.Success, exit);
        Assert.True(File.Exists(path), string.Join('\n', output.Errors));
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(path, null);
        var stdout = string.Join('\n', output.Results);
        Assert.Contains(certificate.Thumbprint, stdout);
        Assert.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))), stdout);
        Assert.Contains("gestor de contraseñas", stdout);
        Assert.Contains("nunca la guardes junto a los discos de export ni en la nube de la réplica", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(path, stdout);
    }

    // Escenario: no sobrescribir
    [Fact]
    public async Task Create_certificate_refuses_an_existing_file_with_certificate_exists_and_leaves_it_unchanged()
    {
        var path = Path.Combine(NewDirectory(), "dataprotection.pfx");
        Assert.Equal(HostCommandLine.Success, await HostCommandLine.RunAsync(["keyring", "create-certificate", "--out", path], new CapturingOutput()));
        var before = File.ReadAllBytes(path);
        var output = new CapturingOutput();

        var exit = await HostCommandLine.RunAsync(["keyring", "create-certificate", "--out", path], output);

        Assert.NotEqual(HostCommandLine.Success, exit);
        Assert.Contains(output.Errors, e => e.Contains("certificate_exists"));
        Assert.Empty(output.Results);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "dc-unit-keyring-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}

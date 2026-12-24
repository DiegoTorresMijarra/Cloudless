using System.ComponentModel;
using System.Diagnostics;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>What <c>systemctl</c> answered.</summary>
public sealed record SystemctlResult(int ExitCode, string Output);

/// <summary>Where the units live and how <c>systemctl</c> is run; tests point these elsewhere.</summary>
public sealed class LinuxStartupOptions
{
    public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>The unit that the <c>.deb</c> installs.</summary>
    public string SystemUnitPath { get; init; } = "/usr/lib/systemd/user/devicecloud-agent.service";

    public string SystemctlPath { get; init; } = "systemctl";

    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Replaces <c>systemctl</c>; null means that it could not be run.</summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task<SystemctlResult?>>? Systemctl { get; init; }
}

/// <summary>A unit of <c>systemd --user</c> (agente-pc.md 2.4 and 11.2).</summary>
public sealed class LinuxStartupRegistration(LinuxStartupOptions? options = null) : IStartupRegistration
{
    private const string Unit = "devicecloud-agent.service";
    private const string ExecStart = "ExecStart=";
    private const string Suffix = " run --background";

    private const string NoSystemd =
        "Este sistema no ofrece systemd de usuario: el agente no arrancará solo. " +
        "Arráncalo a mano con «devicecloud-agent run --background».";

    private readonly LinuxStartupOptions _options = options ?? new();

    // The XDG specification says relative values are ignored.
    private string UserUnit => Path.Combine(
        _options.Variable("XDG_CONFIG_HOME") is ['/', ..] config ? config : Path.Combine(_options.Home, ".config"),
        "systemd", "user", Unit);

    public async Task<StartupRegistrationState> GetStateAsync(CancellationToken ct)
    {
        if (!await IsAvailableAsync(ct))
            return new(StartupRegistrationStatus.Unavailable, Warning: NoSystemd);

        var user = File.Exists(UserUnit);
        if (!user && !File.Exists(_options.SystemUnitPath))
            return new(StartupRegistrationStatus.NotRegistered);

        var answer = (await RunAsync(["is-enabled", Unit], ct))?.Output.Trim();
        var executable = ExecutableOf(UserUnit) ?? ExecutableOf(_options.SystemUnitPath);
        return answer switch
        {
            "enabled" or "enabled-runtime" => new(StartupRegistrationStatus.Registered, executable),
            "masked" or "masked-runtime" => new(StartupRegistrationStatus.Disabled, executable),
            // The unit of the package alone, not enabled, is nobody's registration.
            _ => user
                ? new(StartupRegistrationStatus.Disabled, executable)
                : new(StartupRegistrationStatus.NotRegistered),
        };
    }

    public async Task RegisterAsync(LocalPath executable, CancellationToken ct)
    {
        if (!Path.IsPathRooted(executable.Value) || executable.Value.Any(char.IsControl))
            throw new ArgumentException("Not an absolute path without control characters.", nameof(executable));
        if (!await IsAvailableAsync(ct))
            return;

        var target = ThroughCurrent(executable.Value);
        var changed = false;
        if (ExecutableOf(_options.SystemUnitPath) is { } packaged && Resolve(packaged.Value) == Resolve(target))
        {
            if (File.Exists(UserUnit))
            {
                // Its links point to the file that goes away.
                await RunAsync(["disable", Unit], ct);
                File.Delete(UserUnit);
                changed = true;
            }
        }
        else
        {
            changed = WriteUnit(target);
        }

        if (changed)
            await RequireAsync(["daemon-reload"], ct);
        await RequireAsync(["enable", "--now", Unit], ct);
        // "--now" does not restart a unit that was already running with the old content.
        if (changed)
            await RequireAsync(["try-restart", Unit], ct);
    }

    public async Task UnregisterAsync(CancellationToken ct)
    {
        var available = await IsAvailableAsync(ct);
        var user = File.Exists(UserUnit);
        if (available && (user || File.Exists(_options.SystemUnitPath)))
            await RequireAsync(["disable", "--now", Unit], ct);

        if (!user)
            return;

        File.Delete(UserUnit);
        // Without systemd nobody else removes the link that enabled the unit.
        var wants = Path.Combine(Path.GetDirectoryName(UserUnit)!, "default.target.wants", Unit);
        if (new FileInfo(wants).LinkTarget is not null)
            File.Delete(wants);
        if (available)
            await RequireAsync(["daemon-reload"], ct);
    }

    // The unit must not name a release folder of the tar.gz: an upgrade moves "current" and removes old releases.
    private static string ThroughCurrent(string executable)
    {
        var release = Path.GetDirectoryName(executable);
        var releases = Path.GetDirectoryName(release);
        if (Path.GetFileName(releases) != "releases")
            return executable;

        var current = Path.Combine(Path.GetDirectoryName(releases)!, "current", Path.GetFileName(executable));
        return File.Exists(current) && Resolve(current) == Resolve(executable) ? current : executable;
    }

    // Follows the links of every component.
    private static string Resolve(string path)
    {
        var resolved = "/";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(resolved, part);
            var info = new FileInfo(next);
            resolved = info.LinkTarget is null ? next : info.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }

        return resolved;
    }

    private bool WriteUnit(string executable)
    {
        using var resource = typeof(LinuxStartupRegistration).Assembly.GetManifestResourceStream(Unit)!;
        using var reader = new StreamReader(resource);
        // ':' stops the expansion of variables; '%' still starts a specifier.
        var quoted = executable.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal);
        var content = string.Join('\n', reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n')
            .Select(line => line.StartsWith(ExecStart, StringComparison.Ordinal) ? $"{ExecStart}:\"{quoted}\"{Suffix}" : line));

        if (File.Exists(UserUnit) && File.ReadAllText(UserUnit) == content)
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(UserUnit)!);
        var temporary = UserUnit + ".tmp";
        File.WriteAllText(temporary, content);
        File.SetUnixFileMode(temporary,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        File.Move(temporary, UserUnit, overwrite: true);
        return true;
    }

    // Reads back the line this class and the packages write.
    private static LocalPath? ExecutableOf(string unit)
    {
        if (!File.Exists(unit))
            return null;

        var line = File.ReadLines(unit).FirstOrDefault(l => l.StartsWith(ExecStart + ":\"", StringComparison.Ordinal));
        if (line is null || !line.EndsWith("\"" + Suffix, StringComparison.Ordinal))
            return null;

        var quoted = line[(ExecStart.Length + 2)..^(Suffix.Length + 1)];
        var path = new System.Text.StringBuilder();
        for (var i = 0; i < quoted.Length; i++)
        {
            if (quoted[i] is '\\' or '%' && i + 1 < quoted.Length)
                i++;
            path.Append(quoted[i]);
        }

        return new LocalPath(path.ToString());
    }

    private async Task<bool> IsAvailableAsync(CancellationToken ct) =>
        await RunAsync(["show", "--property=Version"], ct) is { ExitCode: 0 };

    private async Task RequireAsync(string[] arguments, CancellationToken ct)
    {
        var result = await RunAsync(arguments, ct);
        if (result is not { ExitCode: 0 })
        {
            throw new IOException(
                $"systemctl --user {string.Join(' ', arguments)} failed: {result?.Output.Trim() ?? "no answer"}");
        }
    }

    private Task<SystemctlResult?> RunAsync(string[] arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string[] all = ["--user", .. arguments];
        return _options.Systemctl?.Invoke(all, ct) ?? RunProcessAsync(all, ct);
    }

    private async Task<SystemctlResult?> RunProcessAsync(string[] arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(_options.SystemctlPath, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_options.CommandTimeout);
        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception)
        {
            return null;
        }

        using (process)
        {
            try
            {
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var errors = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                var text = await output;
                return new(process.ExitCode, text.Length > 0 ? text : await errors);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
    }
}

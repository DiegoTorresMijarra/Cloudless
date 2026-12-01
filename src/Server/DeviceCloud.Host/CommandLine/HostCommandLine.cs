using DeviceCloud.Host.Observability;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Host.CommandLine;

/// <summary>
/// Where a command writes. Results (a recovery link, a certificate path...) go to standard output and only there, never through
/// <c>ILogger</c> (Q23, issue 0040); errors and usage go to standard error.
/// </summary>
public interface IHostCommandOutput
{
    void WriteResult(string text);
    void WriteError(string text);
}

/// <summary>The real console, read at write time (tests replace it with <c>Console.SetOut</c>).</summary>
public sealed class ConsoleHostCommandOutput : IHostCommandOutput
{
    public void WriteResult(string text) => Console.Out.WriteLine(text);
    public void WriteError(string text) => Console.Error.WriteLine(text);
}

/// <summary>A command refuses to run (missing configuration...): the message goes to standard error and the exit code is 1.</summary>
public sealed class HostCommandException(string message) : Exception(message);

/// <summary>The <c>--name value</c> options of a command, already checked against <see cref="IHostCommand.Options"/>.</summary>
public sealed class HostCommandOptions(IReadOnlyDictionary<string, string> values)
{
    /// <summary>The value of a required option (the parser has guaranteed it is present).</summary>
    public string Required(string name) => values[name];

    public string? Optional(string name) => values.GetValueOrDefault(name);
}

/// <summary>One option of a command, without the leading <c>--</c>.</summary>
public sealed record HostCommandOption(string Name, bool Required);

/// <summary>
/// A command of the command-line mode of the Host (issue 0040; also <c>keyring create-certificate</c> of issue 0448). A command
/// registers only the composition it needs in <see cref="Configure"/>: the HTTP server, the hosted services (migrations,
/// installation code), OpenIddict and the installation certificate are never part of it unless the command adds them.
/// </summary>
public interface IHostCommand
{
    /// <summary>First word: the module (<c>identity</c>, <c>keyring</c>...).</summary>
    string Group { get; }

    /// <summary>Second word: the verb (<c>recover</c>, <c>create-certificate</c>...).</summary>
    string Name { get; }

    /// <summary>Synopsis shown by <c>help</c> and on usage errors, e.g. <c>identity recover --user &lt;nombre&gt;</c>.</summary>
    string Usage { get; }

    /// <summary>One line in Spanish for <c>help</c>.</summary>
    string Description { get; }

    IReadOnlyList<HostCommandOption> Options { get; }

    /// <summary>Registers the services the command needs. Throws <see cref="HostCommandException"/> if the configuration is missing.</summary>
    void Configure(IHostApplicationBuilder builder, HostCommandOptions options);

    /// <summary>Runs inside a DI scope of the built (never started) host and returns the exit code.</summary>
    Task<int> RunAsync(IServiceProvider services, HostCommandOptions options, IHostCommandOutput output, CancellationToken ct);
}

/// <summary>
/// Command-line mode of the Host (issue 0040): <c>dotnet DeviceCloud.Host.dll &lt;grupo&gt; &lt;orden&gt; [--opción valor]...</c>, for
/// example through <c>docker compose exec</c>. It builds a generic host with only what the command registers, runs the command
/// and exits; the HTTP server never starts. Logs keep the redacting JSON format but go to standard error, so standard output
/// carries only the result. Exit codes: <see cref="Success"/>, <see cref="Failure"/> (the command refused or failed) and
/// <see cref="UsageError"/> (unknown command or bad options).
/// </summary>
public static class HostCommandLine
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int UsageError = 2;

    private const string Invocation = "dotnet DeviceCloud.Host.dll";

    /// <summary>The commands of the Host. A new command is one more entry here.</summary>
    public static IReadOnlyList<IHostCommand> Commands { get; } = [new IdentityRecoverCommand(), new KeyringCreateCertificateCommand()];

    /// <summary>
    /// True when the first argument is a word (<c>identity</c>, <c>help</c>...). Server arguments (<c>--urls ...</c>,
    /// <c>--environment=...</c>, <c>clave=valor</c>) keep starting the server.
    /// </summary>
    public static bool IsCommand(string[] args) => args.Length > 0 && !args[0].StartsWith('-') && !args[0].Contains('=');

    public static async Task<int> RunAsync(string[] args, IHostCommandOutput? output = null, Action<IHostApplicationBuilder>? configure = null,
        CancellationToken ct = default)
    {
        output ??= new ConsoleHostCommandOutput();
        if (args is ["help"] or ["--help"] or ["-h"])
        {
            output.WriteResult("Órdenes de Device Cloud:");
            foreach (var line in UsageLines())
                output.WriteResult(line);
            return Success;
        }

        var command = args.Length >= 2 ? Commands.FirstOrDefault(c => c.Group == args[0] && c.Name == args[1]) : null;
        if (command is null)
        {
            output.WriteError($"Orden desconocida: {string.Join(' ', args.Take(2))}. Órdenes disponibles:");
            foreach (var line in UsageLines())
                output.WriteError(line);
            return UsageError;
        }

        if (!TryParse(command, args[2..], out var options, out var problem))
        {
            output.WriteError(problem);
            output.WriteError($"Uso: {Invocation} {command.Usage}");
            return UsageError;
        }

        try
        {
            var builder = CreateBuilder();
            configure?.Invoke(builder);
            command.Configure(builder, options);
            using var host = builder.Build(); // never started: no hosted service, no HTTP server
            await using var scope = host.Services.CreateAsyncScope();
            return await command.RunAsync(scope.ServiceProvider, options, output, ct);
        }
        catch (HostCommandException e)
        {
            output.WriteError(e.Message);
            return Failure;
        }
        catch (OptionsValidationException e)
        {
            output.WriteError($"La configuración no es válida: {e.Message}");
            return Failure;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Typically the database: unreachable, or the schema was never migrated (the command does not migrate).
            output.WriteError($"La orden ha fallado: {e.GetType().Name}: {e.Message}");
            return Failure;
        }
    }

    private static IEnumerable<string> UsageLines() =>
        Commands.Select(c => $"  {Invocation} {c.Usage}\n      {c.Description}");

    private static bool TryParse(IHostCommand command, string[] args, out HostCommandOptions options, out string problem)
    {
        options = new HostCommandOptions(new Dictionary<string, string>());
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                problem = $"Argumento inesperado: {arg}.";
                return false;
            }

            var name = arg[2..];
            if (command.Options.All(o => o.Name != name))
            {
                problem = $"Opción desconocida: {arg}.";
                return false;
            }

            if (values.ContainsKey(name))
            {
                problem = $"La opción {arg} aparece más de una vez.";
                return false;
            }

            if (i + 1 >= args.Length || args[i + 1].Length == 0 || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                problem = $"Falta el valor de la opción {arg}.";
                return false;
            }

            values[name] = args[++i];
        }

        if (command.Options.FirstOrDefault(o => o.Required && !values.ContainsKey(o.Name)) is { } missing)
        {
            problem = $"Falta la opción obligatoria --{missing.Name}.";
            return false;
        }

        options = new HostCommandOptions(values);
        problem = "";
        return true;
    }

    private static HostApplicationBuilder CreateBuilder()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = [], // the options of the command are not configuration
            ContentRootPath = AppContext.BaseDirectory, // appsettings.json next to the dll, whatever the working directory
            EnvironmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                              ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                              ?? Environments.Production,
        });
        // A command resolves only its own services; the rest of a module may need services it does not register (OpenIddict...).
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false }));

        // Same redacting JSON formatter as the server, but every level on standard error: standard output is the result only.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsoleFormatter<RedactingJsonConsoleFormatter, ConsoleFormatterOptions>();
        builder.Logging.AddConsole(o =>
        {
            o.FormatterName = RedactingJsonConsoleFormatter.FormatterName;
            o.LogToStandardErrorThreshold = LogLevel.Trace;
        });
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning); // one command, no SQL chatter
        return builder;
    }
}

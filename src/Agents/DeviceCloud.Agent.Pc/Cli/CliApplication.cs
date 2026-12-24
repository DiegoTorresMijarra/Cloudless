using DeviceCloud.Agent.Pc.Core.Background;
using System.CommandLine;
using DeviceCloud.Agent.Pc.Cli.Commands;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>Parses the line and runs the order. Parse errors and help are written here, in Spanish.</summary>
public static class CliApplication
{
    private const string Name = "devicecloud-agent";

    public static async Task<int> RunAsync(string[] args, CliContext context, CancellationToken ct = default)
    {
        var help = new Option<bool>("--help", "-h") { Description = "Muestra esta ayuda.", Recursive = true };
        var root = new RootCommand("Agente de copia de seguridad de Device Cloud.");
        root.Options.Clear();
        root.Add(help);
        root.Add(new Option<bool>("--allow-privileged") { Description = "Permite ejecutarlo como administrador.", Recursive = true });

        // One line per order.
        root.Add(LinkCommand.Create(context));
        root.Add(UnlinkCommand.Create(context));
        root.Add(StatusCommand.Create(context));
        root.Add(RunNowCommand.Create(context));
        root.Add(RestoreCommand.Create(context));
        root.Add(StartupCommand.Create(context));
        root.Add(StopCommand.Create(context));
        root.Add(VersionCommand.Create(context));

        var parse = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
        var command = parse.CommandResult.Command;
        if (parse.GetValue(help))
        {
            WriteHelp(context.Out, root, command);
            return CliExit.Ok;
        }

        if (parse.Errors.Count > 0 || parse.Action is null)
        {
            context.Error.WriteLine(Explain(parse, command));
            context.Error.WriteLine();
            WriteHelp(context.Error, root, command);
            return CliExit.Usage;
        }

        try
        {
            return await parse.InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false, ProcessTerminationTimeout = TimeSpan.FromSeconds(40) },
                ct);
        }
        catch (OperationCanceledException)
        {
            return CliExit.Interrupted;
        }
        catch (DamagedCredentialException)
        {
            context.Error.WriteLine(
                "La credencial de este equipo está dañada y no se puede leer. "
                + "Bórrala con «unlink --local-only» y vuelve a vincular el equipo con «link».");
            return CliExit.Relink;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            context.Error.WriteLine($"Error: {Safe(e)}");
            return CliExit.Usage;
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        {
            context.Error.WriteLine($"No se ha podido hablar con el servidor: {Safe(e)}");
            return CliExit.Server;
        }
        catch (Exception e)
        {
            // Never a trace on the screen.
            context.Error.WriteLine($"Error inesperado ({e.GetType().Name}): {Safe(e)}");
            return CliExit.Usage;
        }
    }

    private static string Safe(Exception e) => Text.Clean(SecretRedactor.Redact(e.Message));

    // Never echoes a value: a stray argument of link may be the code.
    private static string Explain(ParseResult parse, Command command)
    {
        if (parse.UnmatchedTokens.FirstOrDefault(t => t.StartsWith('-')) is { } option)
            return $"La opción «{Text.Clean(option.Split('=', 2)[0])}» no existe.";
        if (parse.UnmatchedTokens.Count > 0)
            return command.Subcommands.Count > 0 ? "Esa orden no existe." : "Sobra algún argumento.";
        if (command.Subcommands.Count > 0)
            return "Falta la orden.";
        var missing = command.Arguments.FirstOrDefault(a => a.Arity.MinimumNumberOfValues > 0 && parse.GetResult(a)?.Tokens.Count is null or 0);
        return missing is null
            ? "La línea de órdenes no es válida: a alguna opción le falta su valor o está repetida."
            : $"Falta el argumento <{missing.Name}>.";
    }

    private static void WriteHelp(TextWriter output, Command root, Command command)
    {
        var path = command == root ? Name : $"{Name} {command.Name}";
        var arguments = string.Concat(command.Arguments.Select(a => a.Arity.MinimumNumberOfValues > 0 ? $" <{a.Name}>" : $" [<{a.Name}>]"));
        output.WriteLine($"Uso: {path}{(command.Subcommands.Count > 0 ? " <orden>" : "")}{arguments} [opciones]");
        output.WriteLine();
        output.WriteLine(command.Description);
        Section(output, "Argumentos:", command.Arguments.Select(a => ($"<{a.Name}>", a.Description)));
        Section(output, "Órdenes:", command.Subcommands.Select(c => (c.Name, c.Description)));
        var options = command == root ? command.Options : command.Options.Concat(root.Options.Where(o => o.Recursive));
        Section(output, "Opciones:", options.Select(o => (o.Name, o.Description)));
    }

    private static void Section(TextWriter output, string title, IEnumerable<(string Name, string? Description)> rows)
    {
        var all = rows.ToList();
        if (all.Count == 0)
            return;
        output.WriteLine();
        output.WriteLine(title);
        foreach (var (name, description) in all)
            output.WriteLine($"  {name,-20} {description}");
    }
}

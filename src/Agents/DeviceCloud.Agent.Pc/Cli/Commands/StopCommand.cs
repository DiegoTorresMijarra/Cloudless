using System.CommandLine;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class StopCommand
{
    public static Command Create(CliContext context)
    {
        var command = new Command("stop", "Detiene el proceso en segundo plano de forma ordenada.");
        command.SetAction((_, _) => Task.FromResult(CliExit.Usage));
        return command;
    }
}

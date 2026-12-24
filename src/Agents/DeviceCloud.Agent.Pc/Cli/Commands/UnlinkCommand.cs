using System.CommandLine;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class UnlinkCommand
{
    public static Command Create(CliContext context)
    {
        var revoke = new Option<bool>("--revoke") { Description = "Además, revoca el Dispositivo en el servidor." };
        var localOnly = new Option<bool>("--local-only")
        {
            Description = "No llama al servidor: borra solo lo de este equipo. En la web el Dispositivo sigue activo.",
        };
        var startup = new Option<bool>("--disable-startup") { Description = "Quita además el arranque automático." };
        var command = new Command(
            "unlink",
            "Desvincula este equipo y borra la credencial y el estado. No elimina el Dispositivo: usa --revoke o la web.")
        {
            revoke, localOnly, startup,
        };
        command.SetAction((_, _) => Task.FromResult((int)CliExit.Usage));
        return command;
    }
}

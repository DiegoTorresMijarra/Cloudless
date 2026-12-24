using System.CommandLine;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class RestoreCommand
{
    public static Command Create(CliContext context)
    {
        var command = new Command("restore", "Recupera ficheros de la nube en este equipo.")
        {
            new Argument<string>("ruta") { Description = "Ruta dentro de la carpeta del dispositivo, con «/»." },
            new Option<string?>("--root") { Description = "Carpeta del dispositivo o Espacio, si hay varias." },
            new Option<string?>("--version") { Description = "Identificador de una Versión de un fichero (ver --list)." },
            new Option<string?>("--at") { Description = "Como estaba en una fecha (aaaa-mm-dd o RFC 3339)." },
            new Option<bool>("--include-trash") { Description = "Incluye lo que está en la papelera del servidor." },
            new Option<string?>("--to") { Description = "Carpeta de destino." },
            new Option<bool>("--in-place") { Description = "En la ruta de origen de cada fichero." },
            new Option<bool>("--overwrite") { Description = "Sustituye lo que ya exista (va a la papelera o se renombra)." },
            new Option<bool>("--dry-run") { Description = "Dice qué haría sin escribir nada." },
            new Option<bool>("--list") { Description = "Lista el contenido o las Versiones sin restaurar." },
        };
        command.SetAction((_, _) =>
        {
            context.Error.WriteLine("Todavía no disponible.");
            return Task.FromResult(CliExit.Server);
        });
        return command;
    }
}

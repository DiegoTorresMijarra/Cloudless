using System.CommandLine;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class VersionCommand
{
    public static Command Create(CliContext context)
    {
        var command = new Command("version", "Muestra la versión, la plataforma y la clave pública de firma.");
        command.SetAction(_ =>
        {
            context.Out.WriteLine($"Versión: {context.Options.Version}");
            context.Out.WriteLine($"Plataforma: {context.Options.Platform}-{context.Options.Architecture}");
            context.Out.WriteLine(string.IsNullOrEmpty(context.SigningPublicKey)
                ? "Clave pública de firma: esta compilación no tiene clave de firma."
                : $"Clave pública de firma: {context.SigningPublicKey}");
            return CliExit.Ok;
        });
        return command;
    }
}

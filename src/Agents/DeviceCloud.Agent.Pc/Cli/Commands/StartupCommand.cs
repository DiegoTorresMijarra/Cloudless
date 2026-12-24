using System.CommandLine;
#if WINDOWS
using DeviceCloud.Agent.Pc.Platform.Windows;
#endif
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

internal static class StartupCommand
{
    public static Command Create(CliContext context)
    {
        var command = new Command("startup", "Activa o quita el arranque del agente al iniciar la sesión.");
        command.Add(Order(context, "enable", "Arranca el agente al iniciar la sesión.", enable: true));
        command.Add(Order(context, "disable", "Deja de arrancar el agente al iniciar la sesión.", enable: false));
        return command;
    }

    private static Command Order(CliContext context, string name, string description, bool enable)
    {
        var command = new Command(name, description);
        command.SetAction(async (parse, ct) =>
        {
            if (!await Session.CheckAsync(context, parse.GetValue<bool>("--allow-privileged"), ct))
                return CliExit.Usage;
            if (context.Startup is not { } startup)
            {
                context.Error.WriteLine("El arranque automático todavía no está disponible en este sistema.");
                return CliExit.Usage;
            }

            if (!enable)
            {
                await startup.UnregisterAsync(ct);
                context.Out.WriteLine("Arranque automático desactivado.");
                return CliExit.Ok;
            }

            await startup.RegisterAsync(new LocalPath(context.Executable), ct);
            var registered = await startup.GetStateAsync(ct);
            if (registered.Warning is { } warning)
                context.Error.WriteLine(warning);
            if (registered.Status != StartupRegistrationStatus.Registered)
            {
                context.Error.WriteLine("El arranque automático no ha quedado activado.");
                return CliExit.Usage;
            }

            context.Out.WriteLine("Arranque automático activado.");
#if WINDOWS
            if (startup is WindowsStartupRegistration windows)
            {
                context.Out.WriteLine(windows.CurrentMechanism() == WindowsStartupMechanism.RunKey
                    ? "Mecanismo: entrada «Run» del usuario."
                    : "Mecanismo: tarea programada.");
            }
#endif
            return CliExit.Ok;
        });
        return command;
    }
}

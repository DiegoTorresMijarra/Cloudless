using DeviceCloud.Agent.Pc;

if (LaunchModes.Parse(args) == LaunchMode.Cli)
{
    await Console.Error.WriteLineAsync("La línea de comandos todavía no está disponible.");
    return 1;
}

return await AgentHost.RunAsync(args);

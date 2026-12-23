using DeviceCloud.Agent.Pc;

if (LaunchModes.Parse(args) == LaunchMode.Cli)
{
    await Console.Error.WriteLineAsync("La línea de comandos todavía no está disponible.");
    return 1;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSystemd();

await builder.Build().RunAsync();
return 0;

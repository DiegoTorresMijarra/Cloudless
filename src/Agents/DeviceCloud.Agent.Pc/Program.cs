using DeviceCloud.Agent.Pc;

if (LaunchModes.Parse(args) == LaunchMode.Cli)
    return await DeviceCloud.Agent.Pc.Cli.CliApplication.RunAsync(args, AgentHost.CliContext());

return await AgentHost.RunAsync(args);

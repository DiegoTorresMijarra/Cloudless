namespace DeviceCloud.Agent.Pc.Cli;

public static class CliApplication
{
    public static Task<int> RunAsync(string[] args, CliContext context, CancellationToken ct = default) => Task.FromResult(-1);
}

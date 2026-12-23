namespace DeviceCloud.Agent.Pc;

/// <summary>How the single executable was started: as the background process or as the CLI (agente-pc.md 2.3).</summary>
public enum LaunchMode
{
    Cli,
    Background,
}

public static class LaunchModes
{
    public static LaunchMode Parse(IReadOnlyList<string> args) =>
        args is ["run", "--background", ..] ? LaunchMode.Background : LaunchMode.Cli;
}

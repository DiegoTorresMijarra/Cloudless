using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Names of the task and of the <c>Run</c> value; tests use their own.</summary>
public sealed class WindowsStartupOptions
{
    public string TaskName { get; init; } = WindowsStartupTask.Name;

    /// <summary>Under <c>HKEY_CURRENT_USER</c>.</summary>
    public string RunKey { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Run";
}

public enum WindowsStartupMechanism
{
    None,
    ScheduledTask,
    RunKey,
}

/// <summary>A hidden task at logon of this user, or the user's <c>Run</c> key if Windows denies the task (Q96).</summary>
public sealed class WindowsStartupRegistration(WindowsStartupOptions? options = null) : IStartupRegistration
{
    /// <summary>Behaves as if Windows denied the task, for tests.</summary>
    internal bool DenyScheduledTask { get; set; }

    public WindowsStartupMechanism CurrentMechanism() => throw new NotImplementedException(options?.TaskName);

    public Task<StartupRegistrationState> GetStateAsync(CancellationToken ct) => throw new NotImplementedException();

    public Task RegisterAsync(LocalPath executable, CancellationToken ct) => throw new NotImplementedException();

    public Task UnregisterAsync(CancellationToken ct) => throw new NotImplementedException();
}

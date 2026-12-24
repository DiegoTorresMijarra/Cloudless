using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32;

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
    private const int CreateOrUpdate = 6;
    private const int InteractiveToken = 3;

    private readonly WindowsStartupOptions _options = options ?? new();

    /// <summary>Behaves as if Windows denied the task, for tests.</summary>
    internal bool DenyScheduledTask { get; set; }

    private static string Launcher => Path.Combine(Environment.SystemDirectory, "conhost.exe");

    /// <summary>What starts the agent today, for <c>status</c>.</summary>
    public WindowsStartupMechanism CurrentMechanism()
    {
        if (TaskXml() is not null)
            return WindowsStartupMechanism.ScheduledTask;

        return RunValue() is not null ? WindowsStartupMechanism.RunKey : WindowsStartupMechanism.None;
    }

    public Task<StartupRegistrationState> GetStateAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (TaskXml() is { } xml)
        {
            var (executable, enabled) = WindowsStartupTask.Read(xml);
            return Task.FromResult(new StartupRegistrationState(
                enabled ? StartupRegistrationStatus.Registered : StartupRegistrationStatus.Disabled, executable));
        }

        return Task.FromResult(RunValue() is { } line
            ? new StartupRegistrationState(StartupRegistrationStatus.Registered, WindowsStartupTask.ExecutableOf(line))
            : new StartupRegistrationState(StartupRegistrationStatus.NotRegistered));
    }

    public Task RegisterAsync(LocalPath executable, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (TryCreateTask(executable))
        {
            DeleteRunValue();
            return Task.CompletedTask;
        }

        // An older task would win over the Run value.
        TryDeleteTask();
        using var key = Registry.CurrentUser.CreateSubKey(_options.RunKey);
        key.SetValue(_options.TaskName, WindowsStartupTask.CommandLine(Launcher, executable), RegistryValueKind.String);
        return Task.CompletedTask;
    }

    public Task UnregisterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (TaskXml() is not null)
            Call(RootFolder(), "DeleteTask", _options.TaskName, 0);
        DeleteRunValue();
        return Task.CompletedTask;
    }

    private bool TryCreateTask(LocalPath executable)
    {
        if (DenyScheduledTask)
            return false;

        using var identity = WindowsIdentity.GetCurrent();
        var xml = WindowsStartupTask.Xml(identity.User!.Value, Launcher, executable);
        try
        {
            Call(RootFolder(), "RegisterTask", _options.TaskName, xml, CreateOrUpdate, null, null, InteractiveToken, null);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or COMException)
        {
            return false;
        }
    }

    private void TryDeleteTask()
    {
        try
        {
            if (TaskXml() is not null)
                Call(RootFolder(), "DeleteTask", _options.TaskName, 0);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or COMException)
        {
            // Windows denies the scheduler: the Run value is all there is.
        }
    }

    /// <summary>Null without the task, or if Windows does not let this user reach the scheduler.</summary>
    private string? TaskXml()
    {
        try
        {
            var task = Call(RootFolder(), "GetTask", _options.TaskName)!;
            return (string?)Invoke(task, "Xml", BindingFlags.GetProperty, []);
        }
        catch (Exception e) when (e is FileNotFoundException or UnauthorizedAccessException or COMException)
        {
            return null;
        }
    }

    // Task Scheduler 2.0 through late-bound COM: no package, no temporary file and no localized output.
    private static object RootFolder()
    {
        var service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        Call(service, "Connect");
        return Call(service, "GetFolder", "\\")!;
    }

    private static object? Call(object target, string name, params object?[] arguments) =>
        Invoke(target, name, BindingFlags.InvokeMethod, arguments);

    private static object? Invoke(object target, string name, BindingFlags kind, object?[] arguments)
    {
        try
        {
            return target.GetType().InvokeMember(name, kind, null, target, arguments, CultureInfo.InvariantCulture);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }

    private string? RunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_options.RunKey);
        return key?.GetValue(_options.TaskName) as string;
    }

    private void DeleteRunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_options.RunKey, writable: true);
        key?.DeleteValue(_options.TaskName, throwOnMissingValue: false);
    }
}

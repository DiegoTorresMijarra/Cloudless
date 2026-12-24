using System.Diagnostics;
using System.Runtime.Versioning;

namespace DeviceCloud.Contract.Tests.Agent.Windows;

/// <summary>A private scratch folder under the profile of the user, with the system tools the harnesses need.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsSandbox : IDisposable
{
    public string Work { get; } = Directory.CreateTempSubdirectory("dc-windows-").FullName;

    /// <summary>A directory junction: needs no privilege.</summary>
    public static void Junction(string link, string target) => Run("cmd.exe", "/c", "mklink", "/J", link, target);

    public static void Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"'{program} {string.Join(' ', arguments)}' exited with {process.ExitCode}: {output} {error.Result}");
        }
    }

    // Recursive deletion removes junctions themselves and does not enter them.
    public void Dispose() => Directory.Delete(Work, recursive: true);
}

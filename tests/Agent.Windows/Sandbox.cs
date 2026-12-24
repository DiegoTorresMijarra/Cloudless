using System.Diagnostics;

namespace DeviceCloud.Agent.Windows.Tests;

/// <summary>A temporary folder that is removed without ever following a junction.</summary>
internal sealed class Sandbox : IDisposable
{
    public string Work { get; } = Directory.CreateTempSubdirectory("dc-e2e-").FullName;

    public string Folder(string name) => Directory.CreateDirectory(Path.Combine(Work, name)).FullName;

    public static void Junction(string link, string target)
    {
        var (exit, output) = Run("cmd.exe", "/c", "mklink", "/J", link, target);
        Assert.True(exit == 0, $"mklink /J {link} {target} exited {exit}: {output}");
    }

    public static (int Exit, string Output) Run(string program, params string[] args)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return (-1, "timed out after 60 s\n" + output.Result + error.Result);
        }

        return (process.ExitCode, output.Result + error.Result);
    }

    public void Dispose() => Delete(new DirectoryInfo(Work));

    private static void Delete(DirectoryInfo folder)
    {
        foreach (var child in folder.EnumerateFileSystemInfos())
        {
            // A junction is removed as an entry: what it points to is not touched.
            if (child is DirectoryInfo directory && !child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                Delete(directory);
            else
                child.Delete();
        }

        folder.Delete();
    }
}

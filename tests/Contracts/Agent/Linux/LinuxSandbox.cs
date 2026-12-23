using System.Diagnostics;
using System.Runtime.Versioning;

namespace DeviceCloud.Contract.Tests.Agent.Linux;

/// <summary>A private scratch folder and the fake system files that make volume UUIDs deterministic.</summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxSandbox : IDisposable
{
    public LinuxSandbox()
    {
        Work = Directory.CreateTempSubdirectory("dc-linux-").FullName;
        ByUuid = Directory.CreateDirectory(Path.Combine(Work, "by-uuid")).FullName;
        File.CreateSymbolicLink(Path.Combine(ByUuid, "0b8c1f2e-7d55-4a0e-9a53-000000000001"), DeviceOf(Work));
    }

    public string Work { get; }

    public string ByUuid { get; }

    /// <summary>The block device of the mount that holds the path; containers and CI runners have no stable udev links.</summary>
    private static string DeviceOf(string path)
    {
        var (device, source) = File.ReadAllLines("/proc/self/mountinfo")
            .Select(line => line.Split(' '))
            .Select(f => (Mount: f[4], Device: f[2], Source: f[Array.IndexOf(f, "-") + 2]))
            .Where(m => path == m.Mount || path.StartsWith(m.Mount.TrimEnd('/') + "/", StringComparison.Ordinal))
            .OrderBy(m => m.Mount.Length)
            .Select(m => (m.Device, m.Source))
            .Last();
        // Some runners name the root device "/dev/root", which does not exist: ask sysfs for the real node.
        var uevent = $"/sys/dev/block/{device}/uevent";
        var name = File.Exists(uevent)
            ? File.ReadAllLines(uevent).FirstOrDefault(l => l.StartsWith("DEVNAME=", StringComparison.Ordinal))
            : null;
        return name is null ? source : "/dev/" + name["DEVNAME=".Length..];
    }

    public static void Shell(string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{command} failed with {process.ExitCode}.");
    }

    // Not Directory.Delete: it cannot remove a name that is not UTF-8.
    public void Dispose() => Shell("rm", "-rf", "--", Work);
}

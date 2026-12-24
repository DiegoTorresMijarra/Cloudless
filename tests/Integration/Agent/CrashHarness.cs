using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Contract.Tests.Agent.Fakes;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>
/// Issue 0214: the entry point of this assembly, which the crash tests launch as a separate process. It composes the real agent
/// with the real Linux adapters, and its ports can be told to kill the process (SIGKILL: no finally, no flush) at one call,
/// with <c>DC_CRASH=Port.Method:before|after:n</c>. Nothing of this exists in the product.
/// </summary>
public static class CrashHarness
{
    public const string Variable = "DC_CRASH";

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public static async Task<int> Main(string[] args)
    {
        if (args is [])
            return 64;
        var environment = new LinuxProcessEnvironment();
        var paths = environment.Paths;
        // The containers have no /dev/disk/by-uuid: without this no source gets a baseline and nothing is ever deleted.
        var files = Port<IFileSystem>.Wrap(new LinuxFileSystem());
        var services = new BackgroundAgentServices(
            environment,
            Port<ICredentialStore>.Wrap(new LinuxCredentialStore(paths.Config)),
            new LinuxCredentialStore(paths.State),
            files, files.GetVolumeInfoAsync, new FakeDeviceConditions(),
            async ct => Port<IAgentStateStore>.Wrap(await SqliteAgentStateStore.OpenOwnerAsync(paths.State, null, ct)),
            TimeProvider.System, Console.WriteLine)
        {
            TrashBin = new LinuxTrashBin(),
        };
        var options = new BackgroundAgentOptions("devicecloud-agent-pc", "1.0.0", "linux", "x64")
        {
            AllowPrivileged = true,
            InstanceLockPollInterval = TimeSpan.FromMilliseconds(200),
            CommandPollInterval = TimeSpan.FromMilliseconds(200),
            RetryPause = TimeSpan.FromMilliseconds(200),
        };

        if (args[0] == "agent")
            return await new BackgroundAgent(services, options).RunAsync(CancellationToken.None) == BackgroundExit.Stopped ? 0 : 1;

        var context = new CliContext(services, options, Console.Out, Console.Error)
        {
            OpenClientState = async ct => await SqliteAgentStateStore.OpenClientAsync(paths.State, null, ct),
            CurrentDirectory = Environment.GetEnvironmentVariable("HOME")!,
            TimeZone = TimeZoneInfo.Utc,
        };
        return await CliApplication.RunAsync(args[1..], context, CancellationToken.None);
    }

    /// <summary>A port as it is, except that a source root has the identity of a real disk and that it can die.</summary>
    public class Port<T> : DispatchProxy
        where T : class
    {
        private T _inner = null!;
        private int _calls;

        public static T Wrap(T inner)
        {
            var proxy = Create<T, Port<T>>();
            ((Port<T>)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var method = targetMethod!;
            var crash = (Environment.GetEnvironmentVariable(Variable) ?? "").Split(':');
            var here = crash[0] == $"{typeof(T).Name}.{method.Name}"
                && Interlocked.Increment(ref _calls) == int.Parse(crash[2], System.Globalization.CultureInfo.InvariantCulture);
            if (here && crash[1] == "before")
                Die();
            object? result;
            try
            {
                result = method.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
            }
            catch (Exception e)
            {
                ExceptionDispatchInfo.Throw(e);
                throw;
            }

            if (here)
                return DieAfter((Task)result!);
            return result is Task<SourceRootProbe> probe ? Stable(probe) : result;
        }

        private static async Task DieAfter(Task call)
        {
            await call;
            Die();
        }

        private static async Task<SourceRootProbe> Stable(Task<SourceRootProbe> call)
        {
            var probe = await call;
            if (probe is not { Exists: true, Volume: { } volume })
                return probe;
            var identity = probe.Identity?.FileId ?? new FileId("root");
            return probe with
            {
                Volume = volume with { VolumeId = "test-volume", FileIdentityStable = true },
                Identity = new RootIdentity("test-volume", identity),
            };
        }

        private static void Die()
        {
            Console.WriteLine("crash");
            Console.Out.Flush();
            Process.GetCurrentProcess().Kill();
            Thread.Sleep(Timeout.Infinite);
        }
    }
}

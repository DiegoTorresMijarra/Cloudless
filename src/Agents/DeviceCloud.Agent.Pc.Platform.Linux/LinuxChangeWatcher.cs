using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

public sealed class LinuxChangeWatcher : IChangeWatcher
{
    public IChangeSubscription Watch(LocalPath root) => new Subscription();

    internal void Fail(Exception error)
    {
    }

    private sealed class Subscription : IChangeSubscription
    {
        public ChangeBatch Drain() => new([], false);

        public void Dispose()
        {
        }
    }
}

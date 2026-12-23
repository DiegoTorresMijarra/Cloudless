using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>ReadDirectoryChangesW through <see cref="FileSystemWatcher"/>.</summary>
public sealed class WindowsChangeWatcher : IChangeWatcher
{
    public IChangeSubscription Watch(LocalPath root) => throw new NotImplementedException();

    internal void Fail(Exception error) => throw new NotImplementedException();
}

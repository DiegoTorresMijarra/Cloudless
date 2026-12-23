namespace DeviceCloud.Settings.Contracts;

/// <summary>Hot reading for the adapters of the <c>I*Settings</c> ports of each module.</summary>
public interface ISettingsReader
{
    /// <summary>Immutable snapshot; a different object after each change.</summary>
    ISettingsSnapshot Current { get; }
}

public interface ISettingsSnapshot
{
    long Revision { get; }

    /// <summary>Value in force (the default one if the stored value is invalid). Throws <see cref="KeyNotFoundException"/> for a key outside the catalog.</summary>
    string GetJson(string key);
}

public interface ISettingsEvent;

/// <summary>A setting was edited or reset and the snapshot reloaded.</summary>
public sealed record SettingChanged(string Key, long Revision, Guid? ChangedByUserId) : ISettingsEvent;

public interface ISettingsEventHandler<in TEvent> where TEvent : ISettingsEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

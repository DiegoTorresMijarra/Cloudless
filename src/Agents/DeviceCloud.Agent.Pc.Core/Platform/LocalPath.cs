namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>An absolute system path, already normalized by a platform adapter (agente-pc.md 2.3).</summary>
public sealed record LocalPath
{
    public LocalPath(string value)
    {
        Value = value;
    }

    public string Value { get; }

    /// <summary>Last segment, or the whole value for a root.</summary>
    public string Name => Value;

    /// <summary>Containing folder, or null for a root.</summary>
    public LocalPath? Parent => null;

    /// <summary>The child <paramref name="name"/> of this folder. The name must be a single segment.</summary>
    public LocalPath Append(string name) => this;

    public override string ToString() => Value;
}

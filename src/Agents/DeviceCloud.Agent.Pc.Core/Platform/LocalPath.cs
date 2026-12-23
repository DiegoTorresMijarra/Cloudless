namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>An absolute system path, already normalized by a platform adapter (agente-pc.md 2.3).</summary>
/// <remarks>
/// The style follows the value: <c>/...</c> is a POSIX path; <c>X:\...</c> and <c>\\server\share</c> are Windows paths.
/// Trailing separators are removed, except in roots.
/// </remarks>
public sealed record LocalPath
{
    private readonly int _rootLength;

    public LocalPath(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _rootLength = RootLength(value);
        if (_rootLength == 0 || value.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException($"Not an absolute path: '{value}'.", nameof(value));

        var trimmed = value.TrimEnd(Separator(value));
        Value = trimmed.Length < _rootLength ? value[.._rootLength] : trimmed;
    }

    public string Value { get; }

    /// <summary>Last segment, or the whole value for a root.</summary>
    public string Name => IsRoot ? Value : Value[(Value.LastIndexOf(Separator(Value)) + 1)..];

    /// <summary>Containing folder, or null for a root.</summary>
    public LocalPath? Parent =>
        IsRoot ? null : new LocalPath(Value[..Math.Max(_rootLength, Value.LastIndexOf(Separator(Value)))]);

    private bool IsRoot => Value.Length <= _rootLength;

    /// <summary>The child <paramref name="name"/> of this folder. The name must be a single segment.</summary>
    public LocalPath Append(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var separator = Separator(Value);
        if (name is "" or "." or ".." || name.Contains('/', StringComparison.Ordinal) || name.Contains(separator, StringComparison.Ordinal))
            throw new ArgumentException($"Not a single path segment: '{name}'.", nameof(name));

        return new LocalPath(Value[^1] == separator ? Value + name : Value + separator + name);
    }

    public override string ToString() => Value;

    private static char Separator(string value) => value.StartsWith('/') ? '/' : '\\';

    private static int RootLength(string value)
    {
        if (value.StartsWith('/'))
            return 1;
        if (value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\')
            return 3;
        if (!value.StartsWith(@"\\", StringComparison.Ordinal))
            return 0;

        // \\server\share is the root of a UNC path.
        var share = value.IndexOf('\\', 2);
        if (share <= 2 || share == value.Length - 1)
            return 0;
        var end = value.IndexOf('\\', share + 1);
        return end < 0 ? value.Length : end;
    }
}

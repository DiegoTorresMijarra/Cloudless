namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>Pure rules for Windows paths, apart from the native calls so that they can be tested anywhere.</summary>
public static class WindowsPaths
{
    /// <summary>No <c>\\?\</c> prefix, only <c>\</c>, upper case drive letter and no trailing separator except in a drive root.</summary>
    public static string Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var value = path.Replace('/', '\\');
        if (value.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            value = @"\\" + value[8..];
        else if (value.StartsWith(@"\\?\", StringComparison.Ordinal))
            value = value[4..];

        if (value.Length >= 2 && value[1] == ':')
            value = char.ToUpperInvariant(value[0]) + value[1..];

        return new LocalPath(value).Value;
    }

    public static bool IsUnc(string normalized)
    {
        ArgumentNullException.ThrowIfNull(normalized);
        return normalized.StartsWith(@"\\", StringComparison.Ordinal) && !normalized.StartsWith(@"\\?\", StringComparison.Ordinal);
    }

    /// <summary>The form for native calls: no length limit and no rewriting of the names.</summary>
    public static string Extended(string normalized) =>
        IsUnc(normalized) ? @"\\?\UNC\" + normalized[2..] : @"\\?\" + normalized;

    /// <summary>Path of <paramref name="path"/> below <paramref name="root"/>, with <c>/</c>.</summary>
    public static string Relative(LocalPath root, LocalPath path)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(path);
        var folder = root.Value.TrimEnd('\\');
        if (path.Value.TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase))
            return "";

        return path.Value.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase)
            ? path.Value[(folder.Length + 1)..].Replace('\\', '/')
            : throw new ArgumentException($"'{path}' is not below '{root}'.", nameof(path));
    }
}

/// <summary>What the attribute bits and the reparse tag of a Windows entry mean.</summary>
public static class WindowsAttributes
{
    private const uint Hidden = 0x2;
    private const uint System = 0x4;
    private const uint Directory = 0x10;
    private const uint Device = 0x40;
    private const uint ReparsePoint = 0x400;

    // Offline, RecallOnOpen and RecallOnDataAccess: the content is not here.
    private const uint Recall = 0x1000 | 0x40000 | 0x400000;

    // Set in the tag of a reparse point that stands for another path: symbolic links, junctions and mount points.
    private const uint NameSurrogate = 0x20000000;

    public static FsEntryType Type(uint attributes, uint reparseTag)
    {
        // Other reparse points (cloud files, deduplication, compression) are ordinary files and folders.
        if ((attributes & ReparsePoint) != 0 && (reparseTag & NameSurrogate) != 0)
            return FsEntryType.Link;
        if ((attributes & Device) != 0)
            return FsEntryType.Other;
        return (attributes & Directory) != 0 ? FsEntryType.Directory : FsEntryType.File;
    }

    public static FsEntryAttributes Flags(uint attributes, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var flags = FsEntryAttributes.None;
        if ((attributes & Hidden) != 0)
            flags |= FsEntryAttributes.Hidden;
        if ((attributes & System) != 0)
            flags |= FsEntryAttributes.System;
        if ((attributes & Recall) != 0)
            flags |= FsEntryAttributes.CloudPlaceholder;
        if (HasLoneSurrogate(name))
            flags |= FsEntryAttributes.UndecodableName;
        return flags;
    }

    private static bool HasLoneSurrogate(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
                i++;
            else if (char.IsSurrogate(name[i]))
                return true;
        }

        return false;
    }
}

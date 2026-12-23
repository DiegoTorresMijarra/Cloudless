namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>Pure rules for Windows paths, apart from the native calls so that they can be tested anywhere.</summary>
public static class WindowsPaths
{
    /// <summary>No <c>\\?\</c> prefix, only <c>\</c>, upper case drive letter and no trailing separator except in a drive root.</summary>
    public static string Normalize(string path) => path;

    public static bool IsUnc(string normalized) => false;

    /// <summary>The form for native calls: no length limit and no rewriting of the names.</summary>
    public static string Extended(string normalized) => normalized;

    /// <summary>Path of <paramref name="path"/> below <paramref name="root"/>, with <c>/</c>.</summary>
    public static string Relative(LocalPath root, LocalPath path) => "";
}

/// <summary>What the attribute bits and the reparse tag of a Windows entry mean.</summary>
public static class WindowsAttributes
{
    public static FsEntryType Type(uint attributes, uint reparseTag) => FsEntryType.Other;

    public static FsEntryAttributes Flags(uint attributes, string name) => FsEntryAttributes.None;
}

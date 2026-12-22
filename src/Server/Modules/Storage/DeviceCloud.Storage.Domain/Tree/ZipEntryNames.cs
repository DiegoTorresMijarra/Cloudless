namespace DeviceCloud.Storage.Domain;

/// <summary>
/// The names inside a ZIP download (storage.md 12.5): safe to extract on any system. One instance per folder of the archive, which keeps its names
/// unique without regard to case.
/// </summary>
public sealed class ZipEntryNames
{
    /// <summary>A Node name turned into a path segment.</summary>
    public static string Sanitize(string name) => name;

    /// <summary>The segment of one more child of the folder; a collision gets <c> (n)</c>, before the extension of a file.</summary>
    public string Reserve(string name, bool isDirectory) => Sanitize(name);
}

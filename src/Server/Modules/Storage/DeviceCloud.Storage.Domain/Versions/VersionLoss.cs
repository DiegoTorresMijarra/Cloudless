namespace DeviceCloud.Storage.Domain;

/// <summary>The Versions that an admission would make a File lose (storage.md 14.1, U2). Pure.</summary>
public static class VersionLoss
{
    /// <summary>
    /// The Version that a disabled policy replaces and the non-current Versions that retention would purge after the admission and would not purge
    /// without it.
    /// </summary>
    public static IReadOnlyList<FileVersion> Of(IReadOnlyCollection<FileVersion> existing, VersionAdmission admission, VersioningPolicy policy, DateTimeOffset now) => [];
}

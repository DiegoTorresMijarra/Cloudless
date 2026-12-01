using Microsoft.AspNetCore.Hosting;

namespace DeviceCloud.Integration.Tests;

/// <summary>
/// The Host with <c>ConnectionStrings:DeviceCloud</c> registers the FileSystem Blob store (issue 0046), whose default root is
/// <c>/data/blobs</c>. Every test Host that sets a connection string must call <see cref="UseTemporaryBlobRoot"/> so that nothing
/// is written outside a temporary directory (it works for any user, in CI too).
/// </summary>
internal static class TemporaryBlobRoot
{
    private static readonly string Base = Path.Combine(Path.GetTempPath(), "dc-test-blobs-" + Guid.NewGuid().ToString("N"));

    static TemporaryBlobRoot() =>
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (Directory.Exists(Base))
                    Directory.Delete(Base, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: it is a temporary directory.
            }
        };

    /// <summary>A new, empty directory per call (per factory), removed when the test process ends.</summary>
    public static string NewPath() => Path.Combine(Base, Guid.NewGuid().ToString("N"));

    public static IWebHostBuilder UseTemporaryBlobRoot(this IWebHostBuilder builder, string? path = null) =>
        builder.UseSetting("Storage:BlobStore:FileSystem:RootPath", path ?? NewPath());
}

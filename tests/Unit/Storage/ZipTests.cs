using DeviceCloud.Identity.Contracts;
using System.IO.Compression;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0142 (storage.md 12.5): names inside a ZIP, concurrency slots, revalidation while writing and settings ranges.</summary>
public class ZipTests
{
    [Theory]
    [InlineData("..\\..\\evil.bat", ".._.._evil.bat")]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("NUL", "_NUL")]
    [InlineData("com1.log", "_com1.log")]
    [InlineData("LPT9", "_LPT9")]
    [InlineData("console", "console")]
    [InlineData("a:b*c?d\"e<f>g|h/i", "a_b_c_d_e_f_g_h_i")]
    [InlineData("tab\there", "tab_here")]
    [InlineData("notas. . .", "notas")]
    [InlineData("...", "_")]
    [InlineData("..", "_")]
    public void Sanitize_makes_a_segment_safe_on_Windows(string name, string expected) => Assert.Equal(expected, ZipEntryNames.Sanitize(name));

    [Fact]
    public void Collisions_in_a_folder_ignore_case_and_get_a_number_before_the_extension()
    {
        var names = new ZipEntryNames();
        Assert.Equal("a_b.txt", names.Reserve("a:b.txt", isDirectory: false));
        Assert.Equal("A_B (2).TXT", names.Reserve("A?B.TXT", isDirectory: false));
        Assert.Equal("a_b (3).txt", names.Reserve("a_b.txt", isDirectory: false));
        Assert.Equal("v1.0", names.Reserve("v1.0", isDirectory: true));
        Assert.Equal("V1.0 (2)", names.Reserve("V1.0.", isDirectory: true));
        Assert.Equal(".env", names.Reserve(".env", isDirectory: false));
        Assert.Equal(".ENV (2)", names.Reserve(".ENV", isDirectory: false));
    }

    [Fact]
    public void No_segment_leaves_its_folder_and_no_two_are_equal()
    {
        string[] atoms = ["a", "A", ".", "..", " ", "\\", "/", ":", "*", "CON", "nul", " (2)", "\u0001", "ñ", ".txt"];
        var random = new Random(142);
        for (var round = 0; round < 500; round++)
        {
            var names = new ZipEntryNames();
            var segments = Enumerable.Range(0, 20)
                .Select(_ => names.Reserve(string.Concat(Enumerable.Range(0, random.Next(1, 4)).Select(_ => atoms[random.Next(atoms.Length)])), random.Next(2) == 0))
                .ToList();
            Assert.All(segments, s =>
            {
                Assert.DoesNotContain('\\', s);
                Assert.DoesNotContain('/', s);
                Assert.NotEqual("..", s);
                Assert.NotEqual(".", s);
                Assert.NotEqual("", s);
            });
            Assert.Equal(segments.Count, segments.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
    }

    [Fact]
    public void The_slots_are_limited_per_user_and_in_total_and_disposing_frees_them()
    {
        var limiter = new ZipDownloadLimiter();
        Guid ana = Guid.NewGuid(), bea = Guid.NewGuid(), carl = Guid.NewGuid();
        var first = limiter.TryAcquire(ana, 2, 3);
        Assert.NotNull(first);
        Assert.NotNull(limiter.TryAcquire(ana, 2, 3));
        Assert.False(limiter.CanStart(ana, 2, 3));
        Assert.Null(limiter.TryAcquire(ana, 2, 3));
        Assert.NotNull(limiter.TryAcquire(bea, 2, 3));
        Assert.False(limiter.CanStart(carl, 2, 3));
        Assert.Null(limiter.TryAcquire(carl, 2, 3));
        first.Dispose();
        first.Dispose();
        Assert.NotNull(limiter.TryAcquire(carl, 2, 3));
        Assert.Null(limiter.TryAcquire(bea, 2, 3));
    }

    private static ZipDownload Download(int files, int size, int everyFiles, long everyBytes)
    {
        var entries = Enumerable.Range(0, files)
            .Select(i => new ZipEntryPlan($"f{i}", BlobHash.FromBytes(new byte[32]), Guid.NewGuid(), Guid.NewGuid(), size, DateTimeOffset.UnixEpoch))
            .ToList();
        var ticket = new ZipContentTicket(default(CurrentPrincipal)!, Guid.NewGuid(), Guid.NewGuid(), "x.zip", entries);
        return new ZipDownload(ticket, (_, _) => Task.FromResult<Stream>(new MemoryStream(new byte[size])), everyFiles, everyBytes, null);
    }

    [Fact]
    public async Task A_complete_archive_has_every_entry_without_compression_and_dates_inside_the_format()
    {
        var output = new MemoryStream();
        using var download = Download(3, 1000, 100, 1 << 30);
        await download.WriteAsync(output, _ => Task.FromResult(true), default);

        using var zip = new ZipArchive(new MemoryStream(output.ToArray()));
        Assert.Equal(["f0", "f1", "f2"], zip.Entries.Select(e => e.FullName));
        Assert.All(zip.Entries, e => Assert.Equal((1000L, 1000L, 1980), (e.Length, e.CompressedLength, e.LastWriteTime.Year)));
    }

    [Fact]
    public async Task The_archive_is_written_without_synchronous_writes_as_an_HTTP_response_requires()
    {
        var output = new AsyncOnlyStream();
        using var download = Download(3, 100_000, 100, 1 << 30);
        await download.WriteAsync(output, _ => Task.FromResult(true), default);

        using var zip = new ZipArchive(new MemoryStream(output.Written.ToArray()));
        Assert.Equal(3, zip.Entries.Count);
    }

    /// <summary>Like the body of an HTTP response: append only, and synchronous writes or flushes are refused.</summary>
    private sealed class AsyncOnlyStream : Stream
    {
        public MemoryStream Written { get; } = new();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous write.");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => Written.WriteAsync(buffer, ct);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => Written.WriteAsync(buffer, offset, count, ct);
        public override void Flush() => throw new InvalidOperationException("Synchronous flush.");
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(50, 10, 10, 1L << 30, 0)]      // every 10 files: before the 11th
    [InlineData(3, 1 << 20, 100, 300_000L, 0)] // by bytes: inside the first file
    public async Task The_access_is_checked_again_while_writing_and_a_cut_leaves_no_central_directory(int files, int size, int everyFiles, long everyBytes, int checksAllowed)
    {
        var checks = 0;
        var output = new MemoryStream();
        using var download = Download(files, size, everyFiles, everyBytes);

        await Assert.ThrowsAsync<ZipRevokedException>(() => download.WriteAsync(output, _ => Task.FromResult(checks++ < checksAllowed), default));

        Assert.Equal(checksAllowed + 1, checks);
        // Stopped early: inside the first big file, or after the first ten small ones (with their headers).
        Assert.InRange(output.Length, 1, size < 1000 ? 11L * (size + 100) : size);
        Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(output.ToArray())).Entries.Count);
    }

    [Fact]
    public void The_infrastructure_settings_of_the_ZIP_have_the_documented_defaults_and_ranges()
    {
        var zip = new StorageSettingsSnapshot().Zip;
        Assert.Equal((2, 4, 50_000, 100, 256L * 1024 * 1024), (zip.MaxConcurrentPerUser, zip.MaxConcurrentGlobal, zip.MaxScan, zip.RecheckEveryFiles, zip.RecheckEveryBytes));

        var errors = StorageSettingsValidator.Validate(new StorageSettingsSnapshot
        {
            Zip = zip with { MaxConcurrentPerUser = 0, MaxConcurrentGlobal = 33, MaxScan = 999, RecheckEveryFiles = 9, RecheckEveryBytes = (16L << 20) - 1 },
        });
        foreach (var name in new[] { "MaxConcurrentPerUser", "MaxConcurrentGlobal", "MaxScan", "RecheckEveryFiles", "RecheckEveryBytes" })
            Assert.Contains(errors, e => e.StartsWith($"Storage:Zip:{name} ", StringComparison.Ordinal));
    }
}

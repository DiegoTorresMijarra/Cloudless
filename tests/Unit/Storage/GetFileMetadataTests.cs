using System.Buffers.Binary;
using System.Text;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Imaging;
using DeviceCloud.Unit.Tests.Identity;
using SkiaSharp;
using System.Text.Json;
using DeviceCloud.Contract.Tests.Support;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0278 (mcp.md 6.2): <c>GetFileMetadata</c> with fakes of every port but the reading of the dimensions.</summary>
public class GetFileMetadataTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MTime = new(2026, 7, 14, 8, 30, 0, TimeSpan.Zero);

    private sealed class Store : IBlobStore
    {
        public Dictionary<BlobHash, byte[]> Objects { get; } = [];
        public List<ByteRange> Ranges { get; } = [];
        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Objects.ContainsKey(hash));
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
        {
            var r = range ?? throw new InvalidOperationException("Metadata never reads a whole Blob without a range.");
            Ranges.Add(r);
            if (!Objects.TryGetValue(hash, out var bytes))
                throw new BlobNotFoundException(hash);
            return Task.FromResult<Stream>(new MemoryStream(bytes.AsSpan((int)r.Offset, (int)Math.Min(r.Length, bytes.Length - r.Offset)).ToArray()));
        }

        public Task DeleteAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Reader : IImageMetadataReader
    {
        public ImageMetadata? Result { get; set; }
        public Exception? Failure { get; set; }
        public List<(string Type, int Length)> Calls { get; } = [];

        public Task<ImageMetadata?> ReadAsync(Stream content, string detectedType, CancellationToken ct)
        {
            var copy = new MemoryStream();
            content.CopyTo(copy);
            Calls.Add((detectedType, (int)copy.Length));
            return Failure is null ? Task.FromResult(Result) : Task.FromException<ImageMetadata?>(Failure);
        }
    }

    private sealed class Policy(Func<CurrentPrincipal, string, bool> allow) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(allow(principal, action)
                ? new AuthorizationDecision.Allowed(false)
                : new AuthorizationDecision.Denied(DenialReason.NotPermitted));
    }

    private sealed class World
    {
        public FakeNodeRepository Nodes { get; } = new();
        public FakeVersions Versions { get; } = new();
        public Store Blobs { get; } = new();
        public Reader Exif { get; } = new();
        public FakeReadQueries Queries { get; } = new();
        public FakeIdentityQueries Identity { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public IdentityUserSummary Owner { get; }
        public Guid ReadOnly { get; } = Guid.NewGuid();
        public Node Root { get; }
        public Node Folder { get; }
        public Node File { get; }
        public GetFileMetadata Sut { get; }
        private int _hashes;

        public World(int maxHeaderBytes = 1024 * 1024, IImageMetadataReader? reader = null)
        {
            Owner = Identity.Add("lucia");
            Identity.Users[0] = Owner = Owner with { DisplayName = "Lucía \u202EPérez" };
            var tree = new TreeBuilder("Lucía");
            Root = tree.Root;
            Folder = TreeBuilder.Child(Root, [], "Fotos");
            File = TreeBuilder.Child(Folder, [Root], "playa.jpg", NodeKind.File);
            foreach (var node in new[] { Root, Folder, File })
                Nodes.Nodes[node.Id] = node;
            var time = new FakeTimeProvider(Now);
            var guard = new NodeAccessGuard(new Policy((p, action) => p.UserId == Owner.Id || (p.UserId == ReadOnly && action == NodeActions.Read)), Audit, time);
            Sut = new GetFileMetadata(new NodeContent(Nodes, Versions, Blobs, guard, Audit, time), Nodes, Queries, Identity, Blobs, reader ?? Exif,
                new SkiaImageDimensionsReader(), new ImageMetadataSettings(maxHeaderBytes));
        }

        public FileVersion Add(byte[] bytes, bool isCurrent = true, PrincipalRef? author = null)
        {
            var hash = new BlobHash((++_hashes).ToString("x64"));
            var version = new FileVersion(FileVersionId.New(), File.Id, hash, bytes.Length, MTime, Now, author ?? PrincipalRef.ForUser(new UserId(Owner.Id)), null,
                isCurrent, null, null);
            Versions.All.Add(version);
            Blobs.Objects[hash] = bytes;
            return version;
        }

        public Task<FileMetadataView> Get(Guid? versionId = null, bool includeLocation = false, Guid? user = null, Guid? node = null)
        {
            var id = user ?? Owner.Id;
            var principal = new CurrentPrincipal(PrincipalType.User, id, id, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
            return Sut.GetAsync(principal, node ?? File.Id.Value, versionId, includeLocation, null, default);
        }
    }

    private static byte[] Image(SKEncodedImageFormat format, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SteelBlue);
        using var data = bitmap.Encode(format, 80);
        return data.ToArray();
    }

    /// <summary>A PNG whose header declares a huge size and has almost no data.</summary>
    private static byte[] HugePng(int width, int height)
    {
        var png = Image(SKEncodedImageFormat.Png, 1, 1);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        var crc = 0xFFFFFFFFu;
        foreach (var b in png.AsSpan(12, 17))
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), ~crc);
        return png;
    }

    private static readonly ImageMetadata Full = new(9, 9, new DateTime(2026, 7, 14, 10, 30, 0), "Ca\u202Enon", "EOS\nR6", 6, 0.01, 2.8, 100, 35.5,
        "Edit\u200Bor\u202E", new ImageLocation(40.4, -3.7, 650));

    // Escenario: metadatos de una imagen
    [Fact]
    public async Task An_image_answers_its_data_and_dimensions_with_exif_unavailable_without_a_reader()
    {
        var world = new World();
        var version = world.Add(Image(SKEncodedImageFormat.Jpeg, 400, 300));

        var view = await world.Get();

        Assert.Equal(("file", "playa.jpg", world.File.Id.Value, version.Id.Value), (view.Kind, view.Name, view.NodeId, view.VersionId));
        Assert.Equal([new PathItem(world.Root.Id.Value, "Lucía"), new PathItem(world.Folder.Id.Value, "Fotos"), new PathItem(world.File.Id.Value, "playa.jpg")], view.Path);
        Assert.Equal((version.Size, version.BlobHash.Value, MTime, Now), (view.Size, view.Sha256, view.SourceMTime, view.UploadedAt));
        Assert.Equal(("image/jpeg", (int?)400, (int?)300, (ExifView?)null, "unavailable"), (view.DetectedType, view.Width, view.Height, view.Exif, view.ExifStatus));
        Assert.Equal(new FileAuthorView("user", "Lucía Pérez"), view.UploadedBy);
        Assert.Empty(world.Audit.Records);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png, "image/png")]
    [InlineData(SKEncodedImageFormat.Webp, "image/webp")]
    public async Task Png_and_webp_have_dimensions_too(SKEncodedImageFormat format, string type)
    {
        var world = new World();
        world.Add(Image(format, 33, 21));

        var view = await world.Get();

        Assert.Equal((type, (int?)33, (int?)21), (view.DetectedType, view.Width, view.Height));
    }

    [Fact]
    public async Task A_huge_declared_size_is_read_from_the_header_without_decoding()
    {
        var world = new World();
        world.Add(HugePng(100_000, 100_000));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var view = await world.Get();

        Assert.Equal(((int?)100_000, (int?)100_000), (view.Width, view.Height));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16 * 1024 * 1024);
    }

    [Fact]
    public async Task Only_the_header_bytes_of_the_Blob_are_read()
    {
        var world = new World(maxHeaderBytes: 1000);
        world.Add([.. Image(SKEncodedImageFormat.Jpeg, 40, 30), .. new byte[5000]]);

        await world.Get();

        Assert.Equal([new ByteRange(0, 64), new ByteRange(0, 1000)], world.Blobs.Ranges);
        Assert.Equal([("image/jpeg", 1000)], world.Exif.Calls);
    }

    // Escenario: fichero que no es imagen
    [Fact]
    public async Task What_is_not_an_image_has_no_dimensions_nor_exif_and_only_its_header_is_read()
    {
        var world = new World();
        world.Add(Encoding.UTF8.GetBytes(new string('a', 500)));

        var view = await world.Get();

        Assert.Equal(("application/octet-stream", (int?)null, (int?)null, (ExifView?)null, (string?)null),
            (view.DetectedType, view.Width, view.Height, view.Exif, view.ExifStatus));
        Assert.Equal([new ByteRange(0, 64)], world.Blobs.Ranges);
        Assert.Empty(world.Exif.Calls);
    }

    // Escenario: tipo por los bytes
    [Fact]
    public async Task The_type_comes_from_the_bytes_not_from_the_name()
    {
        var world = new World();
        world.Add(Encoding.UTF8.GetBytes("<!doctype html><script></script>"));

        var view = await world.Get();

        Assert.Equal("application/octet-stream", view.DetectedType);
    }

    [Fact]
    public async Task An_empty_file_answers_without_opening_the_Blob()
    {
        var world = new World();
        world.Add([]);

        var view = await world.Get();

        Assert.Equal((0L, "application/octet-stream"), (view.Size, view.DetectedType));
        Assert.Empty(world.Blobs.Ranges);
    }

    [Fact]
    public async Task The_location_is_not_returned_unless_it_is_asked_for_and_texts_are_cleaned()
    {
        var world = new World();
        world.Add(Image(SKEncodedImageFormat.Jpeg, 40, 30));
        world.Exif.Result = Full;

        var view = await world.Get();
        var located = await world.Get(includeLocation: true);

        var expected = new ExifView(new DateTime(2026, 7, 14, 10, 30, 0), "Canon", "EOS R6", 6, 0.01, 2.8, 100, 35.5, "Editor", null);
        Assert.Equal(("ok", expected), (view.ExifStatus, view.Exif));
        Assert.Equal(expected with { Location = new ImageLocation(40.4, -3.7, 650) }, located.Exif);
        // The dimensions come from the header, not from EXIF.
        Assert.Equal(((int?)40, (int?)30), (view.Width, view.Height));
    }

    [Fact]
    public async Task An_image_with_only_a_location_looks_like_one_without_exif()
    {
        var world = new World();
        world.Add(Image(SKEncodedImageFormat.Jpeg, 40, 30));
        world.Exif.Result = new ImageMetadata(Location: new ImageLocation(1, 2, null));

        var view = await world.Get();

        Assert.Equal(((ExifView?)null, "ok"), (view.Exif, view.ExifStatus));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failure_of_the_reader_is_unreadable_and_not_an_error(bool typed)
    {
        var world = new World();
        world.Add(Image(SKEncodedImageFormat.Jpeg, 40, 30));
        world.Exif.Failure = typed ? new UnreadableImageMetadataException("broken") : new IndexOutOfRangeException();

        var view = await world.Get();

        Assert.Equal(("unreadable", (ExifView?)null, (int?)40), (view.ExifStatus, view.Exif, view.Width));
    }

    [Fact]
    public async Task A_path_hides_the_ancestors_that_cannot_be_read()
    {
        var world = new World();
        world.Add([1, 2, 3]);
        world.Queries.Unreadable.Add(world.Root.Id.Value);

        var view = await world.Get();

        Assert.Equal([PathItem.Hidden, new PathItem(world.Folder.Id.Value, "Fotos"), new PathItem(world.File.Id.Value, "playa.jpg")], view.Path);
    }

    [Fact]
    public async Task The_author_of_a_token_is_the_type_and_the_name_of_its_owner()
    {
        var world = new World();
        world.Add([1], author: new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.Token, Guid.NewGuid(), new UserId(world.Owner.Id)));

        var view = await world.Get();

        Assert.Equal(new FileAuthorView("token", "Lucía Pérez"), view.UploadedBy);
    }

    // Escenario: carpeta
    [Fact]
    public async Task A_folder_is_not_a_file()
    {
        var world = new World();

        var error = await Assert.ThrowsAnyAsync<NodeException>(() => world.Get(node: world.Folder.Id.Value));

        Assert.Equal(NodeErrorCodes.NotAFile, error.Code);
    }

    // Escenario: fuera del alcance. The use case denies as the download does; the adapter hides it as node_not_found (mcp.md 8, Q90).
    [Fact]
    public async Task Without_permission_it_is_denied_and_nothing_is_read()
    {
        var world = new World();
        world.Add([1, 2, 3]);

        var error = await Assert.ThrowsAnyAsync<NodeException>(() => world.Get(user: Guid.NewGuid()));

        Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, error.Code);
        Assert.Empty(world.Blobs.Ranges);
    }

    // Escenario: Versión anterior sin history
    [Fact]
    public async Task A_previous_Version_needs_history()
    {
        var world = new World();
        var old = world.Add([1], isCurrent: false);
        world.Add([2]);

        var error = await Assert.ThrowsAnyAsync<NodeException>(() => world.Get(versionId: old.Id.Value, user: world.ReadOnly));
        var view = await world.Get(versionId: old.Id.Value);

        Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, error.Code);
        Assert.Equal(old.Id.Value, view.VersionId);
    }

    [Fact]
    public async Task A_missing_Blob_fails_as_in_the_download_and_is_audited()
    {
        var world = new World();
        var version = world.Add([1, 2, 3]);
        world.Blobs.Objects.Clear();

        var error = await Assert.ThrowsAsync<BlobMissingException>(() => world.Get());

        Assert.Equal(version.Id.Value, error.VersionId);
        Assert.Single(world.Audit.Records);
    }

    // Issue 0279: the canary of the location, with the real reader.
    [Fact]
    public async Task The_location_of_a_real_image_is_nowhere_unless_it_was_asked_for()
    {
        var world = new World(reader: new ExifImageMetadataReader(new ImageMetadataSettings()));
        world.Add(ExifImages.Jpeg(ExifImages.Sample()));

        var view = await world.Get();
        await world.Get(user: world.ReadOnly);

        Assert.Equal("ok", view.ExifStatus);
        Assert.Equal("Model One", view.Exif?.CameraModel);
        Assert.Null(view.Exif!.Location);
        var written = JsonSerializer.Serialize(view) + JsonSerializer.Serialize(world.Audit.Records);
        Assert.DoesNotContain("2.26", written);
        Assert.DoesNotContain("-1.5", written);
        Assert.Equal(-2.26, (await world.Get(includeLocation: true)).Exif!.Location!.Longitude, 6);
    }
}

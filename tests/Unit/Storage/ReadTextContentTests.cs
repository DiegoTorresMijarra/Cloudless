using System.Text;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using Xunit.Abstractions;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0277 (mcp.md 6.1): <c>ReadTextContent</c> with fakes of every port and a Blob store that counts what is read.</summary>
public class ReadTextContentTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private sealed class CountingBlobStore : IBlobStore
    {
        public Dictionary<BlobHash, byte[]> Objects { get; } = [];
        public List<ByteRange?> Ranges { get; } = [];

        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(Objects.ContainsKey(hash));
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
        {
            Ranges.Add(range);
            if (!Objects.TryGetValue(hash, out var bytes))
                throw new BlobNotFoundException(hash);
            var slice = range is { } r ? bytes.AsMemory((int)r.Offset, (int)Math.Min(r.Length, bytes.Length - r.Offset)) : bytes.AsMemory();
            return Task.FromResult<Stream>(new MemoryStream(slice.ToArray()));
        }

        public Task DeleteAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => throw new NotSupportedException();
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
        public CountingBlobStore Blobs { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public Guid Owner { get; } = Guid.NewGuid();
        public Guid Reader { get; } = Guid.NewGuid();
        public Node File { get; }
        public Node Folder { get; }
        public ReadTextContent Sut { get; }
        private int _hashes;

        public World()
        {
            var tree = new TreeBuilder("Lucía");
            Folder = TreeBuilder.Child(tree.Root, [], "Docs");
            File = TreeBuilder.Child(tree.Root, [], "notas.txt", NodeKind.File);
            foreach (var node in new[] { tree.Root, Folder, File })
                Nodes.Nodes[node.Id] = node;
            var time = new FakeTimeProvider(Now);
            var guard = new NodeAccessGuard(new Policy((p, action) => p.UserId == Owner || (p.UserId == Reader && action == NodeActions.Read)), Audit, time);
            Sut = new ReadTextContent(new NodeContent(Nodes, Versions, Blobs, guard, Audit, time), Blobs);
        }

        public FileVersion Add(byte[] bytes, bool isCurrent = true)
        {
            var hash = new BlobHash((++_hashes).ToString("x64"));
            var version = new FileVersion(FileVersionId.New(), File.Id, hash, bytes.Length, Now, Now, PrincipalRef.ForUser(new UserId(Owner)), null, isCurrent, null, null);
            Versions.All.Add(version);
            Blobs.Objects[hash] = bytes;
            return version;
        }

        public Task<TextContentView> Read(long offset = 0, int length = ReadTextContent.DefaultLength, Guid? versionId = null, Guid? expected = null,
            Guid? user = null, Guid? node = null)
        {
            var id = user ?? Owner;
            var principal = new CurrentPrincipal(PrincipalType.User, id, id, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
            return Sut.ReadAsync(principal, node ?? File.Id.Value, versionId, offset, length, expected, null, default);
        }
    }

    private static async Task<NodeException> Fails(Func<Task> action) => await Assert.ThrowsAnyAsync<NodeException>(action);

    private static byte[] Encode(string text, string format) => format switch
    {
        "utf-8" => Encoding.UTF8.GetBytes(text),
        "utf-8-bom" => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)],
        "utf-16le" => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)],
        "utf-16be" => [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)],
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    // Escenario: leer un fichero de texto
    [Theory]
    [InlineData("utf-8", "utf-8", 0)]
    [InlineData("utf-8-bom", "utf-8", 3)]
    [InlineData("utf-16le", "utf-16le", 2)]
    [InlineData("utf-16be", "utf-16be", 2)]
    public async Task A_text_file_is_read_whole_and_the_BOM_is_not_part_of_the_text(string format, string encoding, long start)
    {
        const string text = "Hola, año 2026 €\n😀 fin";
        var world = new World();
        var version = world.Add(Encode(text, format));

        var view = await world.Read();

        Assert.Equal((world.File.Id.Value, version.Id.Value, encoding, text), (view.NodeId, view.VersionId, view.Encoding, view.Text));
        Assert.Equal((version.Size, start, version.Size, false, (long?)null), (view.Size, view.Offset, view.EndOffset, view.HasMore, view.NextOffset));
        Assert.Empty(world.Audit.Records);
    }

    public static TheoryData<string, byte[]> Binaries => new()
    {
        { "png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3] },
        { "pdf without nulls", Encoding.ASCII.GetBytes("%PDF-1.7\nhello") },
        { "gif", Encoding.ASCII.GetBytes("GIF89a-text-like") },
        { "null in utf-8", [(byte)'a', 0, (byte)'b'] },
        { "invalid utf-8", [(byte)'a', 0xC3, 0x28] },
        { "latin-1", [(byte)'a', 0xF1, (byte)'o'] },
        { "utf-16 without BOM", Encoding.Unicode.GetBytes("hola") },
        { "truncated utf-8 at the end", [(byte)'a', 0xE2, 0x82] },
        { "overlong utf-8", [0xC0, 0xAF] },
        { "utf-16 odd length", [0xFF, 0xFE, (byte)'a', 0, (byte)'b'] },
        { "utf-16 lone high surrogate", [0xFF, 0xFE, 0x3D, 0xD8, (byte)'a', 0] },
        { "utf-16 lone low surrogate at the start", [0xFF, 0xFE, 0x00, 0xDE, (byte)'a', 0] },
        { "utf-8 starting with continuations", [0x80, (byte)'a'] },
    };

    // Escenario: binario con nombre de texto
    [Theory]
    [MemberData(nameof(Binaries))]
    public async Task What_is_not_text_is_not_text(string name, byte[] bytes)
    {
        _ = name;
        var world = new World();
        world.Add(bytes);

        Assert.Equal("not_text", (await Fails(() => world.Read())).Code);
    }

    [Fact]
    public async Task A_null_or_invalid_byte_after_the_header_makes_the_tramo_not_text()
    {
        foreach (byte bad in new byte[] { 0x00, 0xFF })
        {
            var world = new World();
            var bytes = Enumerable.Repeat((byte)'a', 10_000).ToArray();
            bytes[5_000] = bad;
            world.Add(bytes);

            Assert.Equal(new string('a', 4096), (await world.Read(0, 4096)).Text);
            Assert.Equal("not_text", (await Fails(() => world.Read(4096, 4096))).Code);
        }
    }

    [Fact]
    public async Task The_encoding_is_decided_by_the_header_even_for_a_later_tramo()
    {
        var world = new World();
        world.Add(Encode(new string('a', 200) + "ñ", "utf-16be"));

        var view = await world.Read(200, 4096);

        Assert.Equal("utf-16be", view.Encoding);
        Assert.Equal(new string('a', 101) + "ñ", view.Text);
    }

    // Escenario: tramos grandes
    [Fact]
    public async Task Only_the_header_and_at_most_length_plus_3_bytes_are_read()
    {
        var world = new World();
        var version = world.Add(Enumerable.Repeat((byte)'a', 3 * 1024 * 1024).ToArray());

        var view = await world.Read();

        Assert.Equal((0L, 1024L * 1024, true, 1024L * 1024), (view.Offset, view.EndOffset, view.HasMore, view.NextOffset));
        Assert.Equal(version.Size, view.Size);
        Assert.Equal([new ByteRange(0, ContentSniffer.HeaderLength), new ByteRange(0, 1024 * 1024 + 3)], world.Blobs.Ranges);

        world.Blobs.Ranges.Clear();
        await world.Read(1000, 4096);
        Assert.Equal([new ByteRange(0, ContentSniffer.HeaderLength), new ByteRange(1000, 4099)], world.Blobs.Ranges);
    }

    // Escenario: offset en mitad de un carácter
    [Theory]
    [InlineData("utf-8", 1, 0 + 4)]
    [InlineData("utf-8", 2, 4)]
    [InlineData("utf-8", 3, 4)]
    [InlineData("utf-8-bom", 1, 3)]
    [InlineData("utf-8-bom", 4, 7)]
    [InlineData("utf-16le", 3, 6)]
    [InlineData("utf-16le", 4, 6)]
    [InlineData("utf-16be", 1, 2)]
    public async Task An_offset_inside_a_character_or_the_BOM_advances_and_the_answer_says_where(string format, long offset, long start)
    {
        var world = new World();
        var bytes = Encode("😀abc", format);
        world.Add(bytes);

        var view = await world.Read(offset);

        Assert.Equal(start, view.Offset);
        Assert.Equal(start == (format == "utf-8-bom" ? 3 : format.StartsWith("utf-16", StringComparison.Ordinal) ? 2 : 0) ? "😀abc" : "abc", view.Text);
        Assert.Equal((bytes.Length, false), (view.EndOffset, view.HasMore));
    }

    // Escenario: UTF-16 con sustitutos
    [Theory]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public async Task A_surrogate_pair_is_never_split(string format)
    {
        var world = new World();
        var text = new string('a', 2047) + "😀" + new string('b', 100); // the pair would straddle byte 4096 of the tramo
        world.Add(Encode(text, format));

        var first = await world.Read(0, 4096);
        var second = await world.Read(first.NextOffset!.Value, 4096);

        Assert.Equal(2 + 4094, first.EndOffset);
        Assert.Equal(new string('a', 2047), first.Text);
        Assert.Equal("😀" + new string('b', 100), second.Text);
    }

    // Propiedad: encadenar tramos reconstruye el texto
    [Theory]
    [InlineData("utf-8", 277001)]
    [InlineData("utf-8-bom", 277002)]
    [InlineData("utf-16le", 277003)]
    [InlineData("utf-16be", 277004)]
    public async Task Chaining_tramos_of_any_size_rebuilds_the_exact_text(string format, int seed)
    {
        output.WriteLine($"seed {seed}");
        string[] alphabet = ["a", "b", " ", "\n", "ñ", "é", "€", "中", "😀", "𝄞", "👍🏽", "\uFEFF", "\u0301", "�"];
        var random = new Random(seed);
        for (var round = 0; round < 300; round++)
        {
            var text = new StringBuilder("a");
            for (var i = random.Next(0, 80); i > 0; i--)
                text.Append(alphabet[random.Next(alphabet.Length)]);
            var world = new World();
            var bytes = Encode(text.ToString(), format);
            world.Add(bytes);

            var rebuilt = new StringBuilder();
            var offset = 0L;
            var context = $"seed {seed}, round {round}";
            for (var steps = 0; ; steps++)
            {
                Assert.True(steps <= bytes.Length, context + ": no progress");
                var length = random.Next(4, random.Next(2) == 0 ? 8 : 64);
                var view = await world.Read(offset, length);
                Assert.True(view.Offset >= offset && view.EndOffset >= view.Offset && view.EndOffset - view.Offset <= length, context);
                rebuilt.Append(view.Text);
                if (!view.HasMore)
                    break;
                offset = view.NextOffset!.Value;
            }
            Assert.True(text.ToString() == rebuilt.ToString(), $"{context}: '{text}' != '{rebuilt}'");

            var arbitrary = await world.Read(random.Next(0, bytes.Length), random.Next(4, 32));
            Assert.Contains(arbitrary.Text, text.ToString(), StringComparison.Ordinal);
        }
    }

    // Escenario: offset fuera de rango
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(long.MaxValue)]
    public async Task An_offset_at_or_past_the_end_is_out_of_range_with_the_size(long offset)
    {
        var world = new World();
        world.Add("abcde"u8.ToArray());

        var error = await Fails(() => world.Read(offset));

        Assert.Equal("offset_out_of_range", error.Code);
        Assert.Equal(5L, error.Extensions!["size"]);
    }

    [Fact]
    public async Task An_empty_file_reads_as_empty_text_without_opening_the_Blob()
    {
        var world = new World();
        var version = world.Add([]);

        var view = await world.Read();

        Assert.Equal((version.Id.Value, "utf-8", "", 0L, 0L, 0L, false), (view.VersionId, view.Encoding, view.Text, view.Size, view.Offset, view.EndOffset, view.HasMore));
        Assert.Empty(world.Blobs.Ranges);
        Assert.Equal("offset_out_of_range", (await Fails(() => world.Read(1))).Code);
    }

    // Escenario: la Versión cambió entre tramos
    [Fact]
    public async Task A_changed_current_Version_is_reported_with_its_id_and_size_and_nothing_is_read()
    {
        var world = new World();
        var old = world.Add("antes"u8.ToArray(), isCurrent: false);
        var current = world.Add("ahora mismo"u8.ToArray());

        var error = await Fails(() => world.Read(expected: old.Id.Value));

        Assert.Equal("version_changed", error.Code);
        Assert.Equal(current.Id.Value, error.Extensions!["versionId"]);
        Assert.Equal(current.Size, error.Extensions["size"]);
        Assert.Empty(world.Blobs.Ranges);
        Assert.Equal("ahora mismo", (await world.Read(expected: current.Id.Value)).Text);
        // With an explicit versionId there is nothing to expect: that Version does not change.
        Assert.Equal("antes", (await world.Read(versionId: old.Id.Value, expected: current.Id.Value)).Text);
    }

    // Escenario: Versión anterior sin history; fuera del alcance
    [Fact]
    public async Task Permissions_are_those_of_the_download()
    {
        var world = new World();
        var old = world.Add("antes"u8.ToArray(), isCurrent: false);
        var current = world.Add("ahora"u8.ToArray());

        Assert.Equal("ahora", (await world.Read(user: world.Reader)).Text);
        Assert.Equal("ahora", (await world.Read(user: world.Reader, versionId: current.Id.Value)).Text);
        Assert.Equal("node_action_denied", (await Fails(() => world.Read(user: world.Reader, versionId: old.Id.Value))).Code);
        Assert.Equal("node_action_denied", (await Fails(() => world.Read(user: Guid.NewGuid()))).Code);
        Assert.Equal("node_not_found", (await Fails(() => world.Read(node: Guid.NewGuid()))).Code);
        Assert.Equal("not_a_file", (await Fails(() => world.Read(node: world.Folder.Id.Value))).Code);
        Assert.Equal("version_not_found", (await Fails(() => world.Read(versionId: Guid.NewGuid()))).Code);
    }

    // Escenario: falta el contenido
    [Fact]
    public async Task A_missing_Blob_is_blob_missing_and_is_recorded_like_in_the_download()
    {
        var world = new World();
        var version = world.Add("hola"u8.ToArray());
        world.Blobs.Objects.Clear();

        Assert.Equal("blob_missing", (await Fails(() => world.Read())).Code);
        var record = Assert.Single(world.Audit.Records);
        Assert.Equal((StorageAuditActions.GcBlobMissing, AuditOutcome.Failed), (record.Action, record.Outcome));
        Assert.Equal(version.Id.Value.ToString(), record.Details!["versionId"]);
    }
}

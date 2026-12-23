using System.Text;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Content;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0141 (storage.md 12.4), domain layer (ADR-0017): the type comes from the first bytes and the ASCII name cannot inject headers.</summary>
public class ContentSnifferTests
{
    private static byte[] B(params object[] parts) => parts.SelectMany(p => p switch
    {
        string s => Encoding.Latin1.GetBytes(s),
        byte[] bytes => bytes,
        int b => [(byte)b],
        _ => throw new ArgumentException("part"),
    }).ToArray();

    private static byte[] Ftyp(string brand) => B(0, 0, 0, 0x20, "ftyp", brand, 0, 0, 0, 0, "mif1isom");

    public static TheoryData<string, byte[], string?> Table() => new()
    {
        { "jpeg", B(0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, "JFIF"), "image/jpeg" },
        { "png", B(0x89, "PNG", 13, 10, 0x1A, 10, 0, 0, 0, 13), "image/png" },
        { "gif87", B("GIF87a", 1, 0), "image/gif" },
        { "gif89", B("GIF89a", 1, 0), "image/gif" },
        { "webp", B("RIFF", 1, 2, 3, 4, "WEBPVP8 "), "image/webp" },
        { "pdf", B("%PDF-1.7\n"), "application/pdf" },
        { "mp4 isom", Ftyp("isom"), "video/mp4" },
        { "mp4 mp42", Ftyp("mp42"), "video/mp4" },
        { "m4v", Ftyp("M4V "), "video/mp4" },
        { "m4a", Ftyp("M4A "), "audio/mp4" },
        { "mov", Ftyp("qt  "), "video/quicktime" },
        { "webm", B(0x1A, 0x45, 0xDF, 0xA3, 0x42, 0x82, 0x84, "webm"), "video/webm" },
        { "matroska", B(0x1A, 0x45, 0xDF, 0xA3, 0x42, 0x82, 0x88, "matroska"), "video/x-matroska" },
        { "ogg vorbis", B("OggS", 0, 2, new byte[22], 1, "vorbis"), "audio/ogg" },
        { "ogg theora", B("OggS", 0, 2, new byte[22], 0x80, "theora"), "video/ogg" },
        { "mp3 id3", B("ID3", 4, 0, 0, 0, 0, 0, 0), "audio/mpeg" },
        { "mp3 frame", B(0xFF, 0xFB, 0x90, 0x64), "audio/mpeg" },
        { "wav", B("RIFF", 1, 2, 3, 4, "WAVEfmt "), "audio/wav" },
        { "flac", B("fLaC", 0, 0, 0, 34), "audio/flac" },

        // ftyp is also the box of still images and other containers: only the video and audio brands count.
        { "heic", Ftyp("heic"), null },
        { "heix", Ftyp("heix"), null },
        { "heif mif1", Ftyp("mif1"), null },
        { "avif", Ftyp("avif"), null },
        { "3gp", Ftyp("3gp4"), null },

        { "html", B("<!DOCTYPE html><script>alert(1)</script>"), null },
        { "html without doctype", B("<html><body onload=alert(1)>"), null },
        { "svg", B("<svg xmlns=\"http://www.w3.org/2000/svg\"><script/></svg>"), null },
        { "xml", B("<?xml version=\"1.0\"?><a/>"), null },
        { "utf-16 bom", B(0xFF, 0xFE, "<", 0, "h", 0), null },
        { "riff of another kind", B("RIFF", 1, 2, 3, 4, "AVI LIST"), null },
        { "aac adts", B(0xFF, 0xF1, 0x50, 0x80), null },
        { "text", B("hola"), null },
        { "empty", Array.Empty<byte>(), null },
        { "truncated png", B(0x89, "PN"), null },
        // HTML behind a real image signature is served as that image (with nosniff), never as HTML.
        { "html behind a png signature", B(0x89, "PNG", 13, 10, 0x1A, 10, "<html><script>alert(1)</script>"), "image/png" },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void The_type_is_detected_from_the_first_bytes(string name, byte[] head, string? expected)
    {
        Assert.NotEmpty(name);
        Assert.Equal(expected, ContentSniffer.Detect(head));
    }

    // Escenario: el nombre del fichero no puede inyectar cabeceras
    [Fact]
    public void The_ASCII_name_never_carries_CR_LF_quotes_or_semicolons()
    {
        Assert.Equal("a__ x=_b.pdf", AsciiFileName.Sanitize("a\"; x=\"b.pdf"));

        var alphabet = "ab .\r\n\t\"';\\/=ñ€\0\u007f\u0085\u2028🎉";
        var runes = alphabet.EnumerateRunes().Select(r => r.ToString()).ToArray();
        var random = new Random(141);
        for (var i = 0; i < 2000; i++)
        {
            var name = string.Concat(Enumerable.Range(0, random.Next(1, 40)).Select(_ => runes[random.Next(runes.Length)]));
            var ascii = AsciiFileName.Sanitize(name);
            Assert.All(ascii, c => Assert.True(c is >= ' ' and <= '~' and not ('"' or ';' or '\\' or '/'), $"U+{(int)c:X4}"));
            Assert.Equal(name.EnumerateRunes().Count(), ascii.Length);
        }
    }
}

/// <summary>Issue 0141, the in-memory ticket store (storage.md 12.4, 12.9).</summary>
public class ContentTicketStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly InMemoryContentTicketStore _store;

    public ContentTicketStoreTests() => _store = new(_time, new FixedStorageSettings(new StorageSettingsSnapshot { ContentTicket = new() { MaxPerSession = 3 } }));

    private static VersionContentTicket Ticket(DownloadDisposition disposition, Guid? session = null)
    {
        var user = Guid.NewGuid();
        var sid = session ?? Guid.NewGuid();
        return new(new CurrentPrincipal(PrincipalType.User, user, user, GlobalRole.User, null, sid, SessionKind.Pwa), sid, disposition, Guid.NewGuid(), Guid.NewGuid(), "video/mp4");
    }

    private void After(TimeSpan elapsed) => _time.Advance(elapsed);

    [Fact]
    public void An_attachment_is_consumed_by_the_first_read_and_never_by_a_HEAD()
    {
        var ticket = Ticket(DownloadDisposition.Attachment);
        Assert.Equal(Start.AddSeconds(60), _store.Add("a", ticket));

        Assert.Same(ticket, _store.Open("a", read: false));
        Assert.Same(ticket, _store.Open("a", read: false));
        Assert.Same(ticket, _store.Open("a", read: true));
        Assert.Null(_store.Open("a", read: true));
        Assert.Null(_store.Open("a", read: false));
    }

    [Fact]
    public void Of_many_simultaneous_reads_of_an_attachment_only_one_gets_it()
    {
        for (var round = 0; round < 50; round++)
        {
            var key = $"k{round}";
            _store.Add(key, Ticket(DownloadDisposition.Attachment));
            using var start = new Barrier(8);
            var winners = 0;
            var threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
            {
                start.SignalAndWait();
                if (_store.Open(key, read: true) is not null)
                    Interlocked.Increment(ref winners);
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            Assert.Equal(1, winners);
        }
    }

    // Escenario: el ticket attachment sin usar caduca
    [Fact]
    public void An_attachment_not_started_in_60_seconds_expires_and_a_HEAD_does_not_extend_it()
    {
        _store.Add("a", Ticket(DownloadDisposition.Attachment));
        After(TimeSpan.FromSeconds(59));
        Assert.NotNull(_store.Open("a", read: false));
        After(TimeSpan.FromSeconds(2));
        Assert.Null(_store.Open("a", read: true));
    }

    // Escenario: caducidad por inactividad
    [Fact]
    public void An_inline_ticket_expires_after_10_minutes_without_use()
    {
        Assert.Equal(Start.AddHours(1), _store.Add("a", Ticket(DownloadDisposition.Inline)));
        After(TimeSpan.FromMinutes(9));
        Assert.NotNull(_store.Open("a", read: true));
        After(TimeSpan.FromMinutes(9));
        Assert.NotNull(_store.Open("a", read: false));
        After(TimeSpan.FromMinutes(10));
        Assert.Null(_store.Open("a", read: true));
    }

    // Escenario: vida máxima
    [Fact]
    public void An_inline_ticket_used_every_few_minutes_expires_one_hour_after_its_creation()
    {
        _store.Add("a", Ticket(DownloadDisposition.Inline));
        for (var minute = 7; minute < 60; minute += 7)
        {
            After(TimeSpan.FromMinutes(7));
            Assert.NotNull(_store.Open("a", read: true));
        }
        After(TimeSpan.FromMinutes(5));
        Assert.Null(_store.Open("a", read: true));
    }

    [Fact]
    public void Over_the_limit_of_a_Session_the_oldest_ticket_of_that_Session_is_discarded()
    {
        var session = Guid.NewGuid();
        _store.Add("other", Ticket(DownloadDisposition.Inline));
        foreach (var key in new[] { "1", "2", "3", "4" })
            _store.Add(key, Ticket(DownloadDisposition.Inline, session));

        Assert.Null(_store.Open("1", read: false));
        Assert.All(new[] { "2", "3", "4", "other" }, key => Assert.NotNull(_store.Open(key, read: false)));
        Assert.Equal(4, _store.Count);
    }

    [Fact]
    public void Expired_tickets_are_released_when_another_is_added()
    {
        for (var i = 0; i < 100; i++)
            _store.Add($"a{i}", Ticket(DownloadDisposition.Attachment));
        _store.Add("inline", Ticket(DownloadDisposition.Inline));
        Assert.Equal(101, _store.Count);

        After(TimeSpan.FromHours(2));
        _store.Add("new", Ticket(DownloadDisposition.Inline));

        Assert.Equal(1, _store.Count);
    }

    private static ZipContentTicket Zip(Guid user, Guid? session = null)
    {
        var sid = session ?? Guid.NewGuid();
        return new(new CurrentPrincipal(PrincipalType.User, user, user, GlobalRole.User, null, sid, SessionKind.Pwa), sid, Guid.NewGuid(), "x.zip", []);
    }

    [Fact]
    public void A_third_pending_ZIP_ticket_of_a_user_discards_the_oldest_of_theirs()
    {
        var (ana, bea) = (Guid.NewGuid(), Guid.NewGuid());
        _store.Add("other", Zip(bea));
        foreach (var hash in new[] { "a", "b", "c" })
            Assert.NotNull((object?)_store.Add(hash, Zip(ana)));

        Assert.Null(_store.Open("a", read: false));
        Assert.All(new[] { "b", "c", "other" }, hash => Assert.NotNull(_store.Open(hash, read: false)));
    }

    [Fact]
    public void At_the_total_of_pending_ZIP_tickets_nobody_loses_theirs_to_another_user()
    {
        var users = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        for (var i = 0; i < 8; i++)
            _store.Add($"t{i}", Zip(users[i / 2]));

        Assert.Null((object?)_store.Add("fifth", Zip(Guid.NewGuid())));
        Assert.Null(_store.Open("fifth", read: false));
        Assert.Equal(8, _store.Count);
    }

    [Fact]
    public void At_the_total_a_user_with_one_pending_replaces_their_own()
    {
        var users = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToList();
        var owners = new[] { 0, 0, 1, 1, 2, 2, 3, 4 };
        for (var i = 0; i < owners.Length; i++)
            _store.Add($"t{i}", Zip(users[owners[i]]));

        Assert.NotNull((object?)_store.Add("new", Zip(users[3])));

        Assert.Null(_store.Open("t6", read: false));
        Assert.NotNull(_store.Open("new", read: false));
        Assert.Equal(8, _store.Count);
    }

    [Fact]
    public void A_started_or_expired_ZIP_ticket_stops_being_pending()
    {
        var ana = Guid.NewGuid();
        _store.Add("a", Zip(ana));
        _store.Add("b", Zip(ana));
        Assert.NotNull(_store.Open("b", read: true));
        _store.Add("c", Zip(ana));
        Assert.NotNull(_store.Open("a", read: false));

        After(TimeSpan.FromSeconds(61));
        for (var i = 0; i < 4; i++)
        {
            var user = Guid.NewGuid();
            Assert.NotNull((object?)_store.Add($"x{i}", Zip(user)));
            Assert.NotNull((object?)_store.Add($"y{i}", Zip(user)));
        }
    }

    [Fact]
    public void ZIP_tickets_are_counted_apart_from_the_Version_tickets_of_a_Session()
    {
        var session = Guid.NewGuid();
        var ana = Guid.NewGuid();
        foreach (var hash in new[] { "v1", "v2", "v3" })
            _store.Add(hash, Ticket(DownloadDisposition.Inline, session));
        _store.Add("z1", Zip(ana, session));
        _store.Add("z2", Zip(ana, session));

        Assert.All(new[] { "v1", "v2", "v3", "z1", "z2" }, hash => Assert.NotNull(_store.Open(hash, read: false)));
    }
}

/// <summary>Issue 0141, application layer (ADR-0017): every use of a ticket checks the Session and authorises again.</summary>
public class ContentTicketUseTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeNodeRepository _nodes = new();
    private readonly FakeVersions _versions = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly PngBlobs _blobs = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly ContentTickets _sut;
    private readonly InMemoryContentTicketStore _store;
    private readonly Node _file;
    private readonly CurrentPrincipal _user;
    private readonly HashSet<string> _denied = [];
    private readonly List<(string Action, GlobalRole Role)> _checked = [];

    private sealed class PngBlobs : IBlobStore
    {
        public static readonly byte[] Bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(true);
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct) => Task.FromResult<Stream>(
            new MemoryStream(range is { } r ? Bytes.AsSpan((int)r.Offset, (int)Math.Min(r.Length, Bytes.Length - r.Offset)).ToArray() : Bytes));
        public Task DeleteAsync(BlobHash hash, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Authorization(ContentTicketUseTests owner) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
        {
            owner._checked.Add((action, principal.Role));
            return Task.FromResult<AuthorizationDecision>(owner._denied.Contains(action)
                ? new AuthorizationDecision.Denied(DenialReason.NotPermitted)
                : new AuthorizationDecision.Allowed(false));
        }
    }

    public ContentTicketUseTests()
    {
        var tree = new TreeBuilder("Lucía");
        _file = TreeBuilder.Child(tree.Root, [], "a.png", NodeKind.File);
        _nodes.Nodes[tree.Root.Id] = tree.Root;
        _nodes.Nodes[_file.Id] = _file;
        _versions.All.Add(Version('a', isCurrent: true));

        var summary = _identity.Add("lucia", GlobalRole.Superadmin);
        _user = new(PrincipalType.User, summary.Id, summary.Id, GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);
        _identity.ActiveSessions.Add(_user.SessionId!.Value);

        var guard = new NodeAccessGuard(new Authorization(this), _audit, _time);
        _store = new(_time, new FixedStorageSettings());
        _sut = new ContentTickets(new NodeContent(_nodes, _versions, _blobs, guard, _audit, _time), _nodes, _versions, _blobs, guard, _store, _identity,
            new ZipDownloadLimiter(), new FixedStorageSettings(), _audit, _time);
    }

    private FileVersion Version(char hash, bool isCurrent) => new(FileVersionId.New(), _file.Id, new BlobHash(new string(hash, 64)), PngBlobs.Bytes.Length, Now, Now,
        PrincipalRef.ForUser(new UserId(Guid.NewGuid())), null, isCurrent, null);

    private Task<IssuedContentTicket> Issue() => _sut.IssueAsync(_user, _file.Id.Value, null, DownloadDisposition.Inline, null, default);

    private async Task<string?> Open(string ticket)
    {
        try
        {
            var content = await _sut.OpenAsync(ticket, headersOnly: false, null, null, default);
            await content.Download.DisposeAsync();
            return null;
        }
        catch (NodeException e)
        {
            return e.Code;
        }
    }

    [Fact]
    public async Task The_ticket_is_256_random_bits_and_only_its_hash_is_a_key_of_the_store()
    {
        var (first, second) = (await Issue(), await Issue());

        Assert.Matches("^[A-Za-z0-9_-]{43}$", first.Ticket);
        Assert.NotEqual(first.Ticket, second.Ticket);
        Assert.Null(_store.Open(first.Ticket, read: false));
        Assert.Equal(("image/png", DownloadDisposition.Inline, Now.AddHours(1)), (first.ContentType, first.Disposition, first.ExpiresAt));
    }

    [Fact]
    public async Task Each_use_checks_the_Session_and_authorises_again()
    {
        var ticket = (await Issue()).Ticket;
        _checked.Clear();

        Assert.Null(await Open(ticket));
        Assert.Null(await Open(ticket));
        Assert.Equal([NodeActions.Read, NodeActions.Read], _checked.Select(c => c.Action));

        _identity.ActiveSessions.Clear();
        Assert.Equal("content_ticket_invalid", await Open(ticket));
    }

    [Fact]
    public async Task A_lost_permission_invalidates_the_ticket()
    {
        var ticket = (await Issue()).Ticket;
        _denied.Add(NodeActions.Read);

        Assert.Equal("content_ticket_invalid", await Open(ticket));
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.AccessDenied);
    }

    [Fact]
    public async Task A_Version_that_stops_being_current_asks_for_history()
    {
        var ticket = (await Issue()).Ticket;
        var old = _versions.All.Single();
        _versions.All[0] = new(old.Id, old.NodeId, old.BlobHash, old.Size, old.SourceMTime, old.UploadedAt, old.UploadedBy, null, false, Now);
        _denied.Add(NodeActions.History);

        Assert.Equal("content_ticket_invalid", await Open(ticket));
        Assert.Equal(NodeActions.History, _checked[^1].Action);
    }

    [Fact]
    public async Task The_role_is_read_again_and_not_taken_from_the_stored_principal()
    {
        var ticket = (await Issue()).Ticket;
        _identity.Users[0] = _identity.Users[0] with { Role = GlobalRole.User };
        _checked.Clear();

        Assert.Null(await Open(ticket));

        Assert.Equal(GlobalRole.User, Assert.Single(_checked).Role);
    }
}

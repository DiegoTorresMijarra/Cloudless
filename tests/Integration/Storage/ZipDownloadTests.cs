using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using static DeviceCloud.Integration.Tests.Storage.ContentTicketEndpointsTests;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0142 (storage.md 12.5): folders downloaded as a ZIP in streaming, with the real Host, PostgreSQL and the file system Blob store
/// (ADR-0017, integration layer).
/// </summary>
public sealed class ZipDownloadTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class SettingsOverride(IStorageSettings inner, Func<ZipSettings, ZipSettings> zip) : IStorageSettings
    {
        public StorageSettingsSnapshot Current => inner.Current with { Zip = zip(inner.Current.Zip) };
    }

    /// <summary>Counts the Blobs opened by requests and lets a test act (or hold the download) at a given point.</summary>
    private sealed class Probe
    {
        private int _opened;
        private Func<int, CancellationToken, Task>? _onOpen;
        public int Opened => Volatile.Read(ref _opened);

        /// <summary>Setting it restarts the count: preparing the files also opens Blobs.</summary>
        public Func<int, CancellationToken, Task>? OnOpen
        {
            get => _onOpen;
            set
            {
                Volatile.Write(ref _opened, 0);
                _onOpen = value;
            }
        }
        public Task OpenedAsync(CancellationToken ct)
        {
            var number = Interlocked.Increment(ref _opened);
            return OnOpen?.Invoke(number, ct) ?? Task.CompletedTask;
        }
    }

    private sealed class ProbedBlobStore(IBlobStore inner, Probe probe, IHttpContextAccessor http) : IBlobStore
    {
        public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => inner.ExistsAsync(hash, ct);
        public Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct) => inner.PutAsync(hash, content, size, ct);
        public async Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
        {
            // The thumbnail worker opens the same Blobs in the background, whenever it gets to them: it is not part of the download.
            if (http.HttpContext is not null)
                await probe.OpenedAsync(ct);
            return await inner.OpenReadAsync(hash, range, ct);
        }
        public Task DeleteAsync(BlobHash hash, CancellationToken ct) => inner.DeleteAsync(hash, ct);
        public IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct) => inner.ListAsync(ct);
    }

    private async Task<OidcTestHost> StartAsync(Probe? probe = null, Func<ZipSettings, ZipSettings>? zip = null)
    {
        var database = $"zip_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: services =>
            {
                if (probe is not null)
                {
                    var store = services.Last(d => d.ServiceType == typeof(IBlobStore));
                    services.AddHttpContextAccessor();
                    services.AddSingleton<IBlobStore>(sp =>
                        new ProbedBlobStore((IBlobStore)store.ImplementationFactory!(sp), probe, sp.GetRequiredService<IHttpContextAccessor>()));
                }
                if (zip is not null)
                    services.AddSingleton<IStorageSettings>(sp => new SettingsOverride(new StorageSettings(sp.GetRequiredService<IOptionsMonitor<StorageOptions>>()), zip));
            });
    }

    private static async Task<Guid> FolderAsync(OidcTestHost host, Lucia lucia, Guid parent, string name)
    {
        var response = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, lucia.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<Guid> FileAsync(OidcTestHost host, Lucia lucia, Guid folder, string name, byte[] content) =>
        CommitAsync(host, lucia with { Root = folder }, name, content);

    /// <summary>A user with <c>read</c> on <paramref name="folder"/> and nothing else, and its login.</summary>
    private static async Task<(string Bearer, Guid Id)> ReaderAsync(OidcTestHost host, Lucia lucia, Guid folder)
    {
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        await AceAsync(host, lucia, folder, pablo.Value, ["read"], []);
        return (await LoginAsync(host, "pablo"), pablo.Value);
    }

    private static async Task AceAsync(OidcTestHost host, Lucia lucia, Guid node, Guid user, string[] allow, string[] deny)
    {
        var response = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{user}", new { allow, deny }, lucia.Bearer);
        Assert.True(response.IsSuccessStatusCode, $"ACE: {response.StatusCode}");
    }

    private static Task<HttpResponseMessage> PostAsync(OidcTestHost host, string bearer, Guid node) =>
        SendAsync(host, HttpMethod.Post, $"/api/nodes/{node}/zip-tickets", null, bearer);

    private sealed record Ticket(string Url, int FileCount, long TotalBytes, DateTimeOffset ExpiresAt);

    private static async Task<Ticket> TicketAsync(OidcTestHost host, string bearer, Guid node)
    {
        var response = await PostAsync(host, bearer, node);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return new Ticket(body.GetProperty("url").GetString()!, body.GetProperty("fileCount").GetInt32(), body.GetProperty("totalBytes").GetInt64(),
            body.GetProperty("expiresAt").GetDateTimeOffset());
    }

    /// <summary>The GET or HEAD a browser does: no <c>Authorization</c>, and the body is not buffered.</summary>
    private static async Task<HttpResponseMessage> UseAsync(OidcTestHost host, string url, bool head = false, string? range = null)
    {
        var request = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, url);
        if (range is not null)
            request.Headers.TryAddWithoutValidation("Range", range);
        return await host.SecureClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    /// <summary>The whole download; a cut connection throws, either on the headers or on the body.</summary>
    private static async Task<byte[]> DownloadAsync(OidcTestHost host, string url)
    {
        using var response = await UseAsync(host, url);
        return await response.Content.ReadAsByteArrayAsync();
    }

    private static async Task<ZipArchive> ArchiveAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
    }

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await JsonAsync(response);
        Assert.Equal((status, code), (response.StatusCode, body.GetProperty("code").GetString()));
        return body;
    }

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    // Escenario: descargar una carpeta
    [Fact]
    public async Task A_folder_is_downloaded_with_its_tree_without_compression_and_passes_unzip()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        var trips = await FolderAsync(host, lucia, docs, "Viajes ñ");
        await FolderAsync(host, lucia, docs, "vacía");
        var one = Png(100_000, 1);
        var two = Png(50_000, 2);
        await FileAsync(host, lucia, docs, "foto.png", one);
        await FileAsync(host, lucia, trips, "mapa.png", two);

        var ticket = await TicketAsync(host, lucia.Bearer, docs);
        var response = await UseAsync(host, ticket.Url);
        var bytes = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal((2, 150_000L), (ticket.FileCount, ticket.TotalBytes));
        Assert.Matches("^/api/content/[A-Za-z0-9_-]{43}$", ticket.Url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("Docs.zip", response.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Equal("nosniff", string.Join(",", response.Headers.GetValues("X-Content-Type-Options")));
        Assert.False(response.Headers.Contains("Accept-Ranges"));
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Equal(["Viajes ñ/mapa.png", "foto.png", "vacía/"], archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        Assert.All(archive.Entries, e => Assert.Equal(e.Length, e.CompressedLength));
        Assert.Equal(one, Read(archive.GetEntry("foto.png")!));
        Assert.Equal(two, Read(archive.GetEntry("Viajes ñ/mapa.png")!));
        await UnzipTestAsync(bytes);
    }

    private static async Task UnzipTestAsync(byte[] zip)
    {
        var path = Path.Combine(Path.GetTempPath(), $"dc-{Guid.NewGuid():N}.zip");
        await File.WriteAllBytesAsync(path, zip);
        try
        {
            using var unzip = Process.Start(new ProcessStartInfo("unzip", ["-tqq", path]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = await unzip.StandardOutput.ReadToEndAsync() + await unzip.StandardError.ReadToEndAsync();
            await unzip.WaitForExitAsync();
            Assert.True(unzip.ExitCode == 0, output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Without the unzip tool (Windows) the archive is only checked by ZipArchive.
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Escenario: solo entra lo que puedo leer
    [Fact]
    public async Task A_subfolder_with_Deny_is_neither_in_the_ZIP_nor_in_the_totals()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        var hidden = await FolderAsync(host, lucia, docs, "privado");
        await FileAsync(host, lucia, docs, "a.png", Png(1000, 1));
        await FileAsync(host, lucia, hidden, "secreto.png", Png(2000, 2));
        var pablo = await ReaderAsync(host, lucia, docs);
        await AceAsync(host, lucia, hidden, pablo.Id, [], ["read"]);

        var ticket = await TicketAsync(host, pablo.Bearer, docs);
        using var archive = await ArchiveAsync(await UseAsync(host, ticket.Url));

        Assert.Equal((1, 1000L), (ticket.FileCount, ticket.TotalBytes));
        Assert.Equal(["a.png"], archive.Entries.Select(e => e.FullName));
    }

    // Escenario: nombres peligrosos en Windows
    [Fact]
    public async Task Dangerous_names_are_sanitized_and_collisions_are_numbered()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        await FileAsync(host, lucia, docs, "..\\..\\evil.bat", Png(100, 1));
        await FileAsync(host, lucia, docs, "CON", Png(100, 2));
        await FileAsync(host, lucia, docs, "a:b.txt", Png(100, 3));
        await FileAsync(host, lucia, docs, "a?b.txt", Png(100, 4));

        var ticket = await TicketAsync(host, lucia.Bearer, docs);
        using var archive = await ArchiveAsync(await UseAsync(host, ticket.Url));

        Assert.Equal([".._.._evil.bat", "_CON", "a_b (2).txt", "a_b.txt"], archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
    }

    // Escenario: demasiados ficheros
    [Fact]
    public async Task Too_many_files_is_413_zip_too_large_without_a_ticket()
    {
        await using var host = await StartAsync(zip: z => z with { MaxFiles = 100 });
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        var content = Png(10, 1);
        for (var i = 0; i < 150; i++)
            await FileAsync(host, lucia, docs, $"f{i:000}.png", content);

        var response = await PostAsync(host, lucia.Bearer, docs);

        var body = await ProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "zip_too_large");
        Assert.InRange(body.GetProperty("fileCount").GetInt32(), 101, 150);
        Assert.Equal(100, body.GetProperty("maxFiles").GetInt32());
        Assert.Contains("export", body.GetProperty("detail").GetString());
        Assert.False(body.TryGetProperty("url", out _));
    }

    [Fact]
    public async Task Too_many_bytes_is_413_zip_too_large()
    {
        await using var host = await StartAsync(zip: z => z with { MaxBytes = 1500 });
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        await FileAsync(host, lucia, docs, "a.png", Png(1000, 1));
        await FileAsync(host, lucia, docs, "b.png", Png(1000, 2));

        var body = await ProblemAsync(await PostAsync(host, lucia.Bearer, docs), HttpStatusCode.RequestEntityTooLarge, "zip_too_large");

        Assert.Equal((2000L, 1500L), (body.GetProperty("totalBytes").GetInt64(), body.GetProperty("maxBytes").GetInt64()));
    }

    // Escenario: el recorrido está acotado
    [Fact]
    public async Task The_scan_is_limited_counting_the_nodes_that_cannot_be_read()
    {
        await using var host = await StartAsync(zip: z => z with { MaxScan = 8 });
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        var pablo = await ReaderAsync(host, lucia, docs);
        for (var i = 0; i < 10; i++)
            await AceAsync(host, lucia, await FolderAsync(host, lucia, docs, $"d{i}"), pablo.Id, [], ["read"]);

        foreach (var bearer in new[] { pablo.Bearer, lucia.Bearer })
        {
            var body = await ProblemAsync(await PostAsync(host, bearer, docs), HttpStatusCode.RequestEntityTooLarge, "zip_scan_limit_exceeded");

            Assert.Equal((9, 8), (body.GetProperty("scanned").GetInt32(), body.GetProperty("maxScan").GetInt32()));
        }
    }

    // Escenario: límite de descargas simultáneas
    [Fact]
    public async Task A_third_download_of_a_user_is_429_and_a_disconnection_frees_the_slot()
    {
        var probe = new Probe();
        var holding = new SemaphoreSlim(0);
        await using var host = await StartAsync(probe);
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        await FileAsync(host, lucia, docs, "a.txt", [1, 2, 3, 4]);
        var urls = new List<string>();
        for (var i = 0; i < 2; i++)
            urls.Add((await TicketAsync(host, lucia.Bearer, docs)).Url);
        probe.OnOpen = async (_, ct) =>
        {
            holding.Release();
            await Task.Delay(Timeout.Infinite, ct); // held until the client goes away
        };
        // A user has two pending tickets at most, so each one past that is asked for after opening another.
        var first = await UseAsync(host, urls[0]);
        Assert.True(await holding.WaitAsync(TimeSpan.FromSeconds(30)));
        urls.Add((await TicketAsync(host, lucia.Bearer, docs)).Url);
        var second = await UseAsync(host, urls[1]);
        Assert.True(await holding.WaitAsync(TimeSpan.FromSeconds(30)));

        var third = await UseAsync(host, urls[2]);
        var post = await PostAsync(host, lucia.Bearer, docs);

        await ProblemAsync(third, HttpStatusCode.TooManyRequests, "too_many_zip_downloads");
        Assert.NotNull(third.Headers.RetryAfter);
        await ProblemAsync(post, HttpStatusCode.TooManyRequests, "too_many_zip_downloads");
        // The rejected ticket was consumed.
        await ProblemAsync(await UseAsync(host, urls[2]), HttpStatusCode.NotFound, "content_ticket_invalid");

        first.Dispose();
        var deadline = Stopwatch.StartNew();
        HttpResponseMessage after;
        while ((after = await PostAsync(host, lucia.Bearer, docs)).StatusCode == HttpStatusCode.TooManyRequests && deadline.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(50);
        Assert.Equal(HttpStatusCode.Created, after.StatusCode);
        second.Dispose();
    }

    // Escenario: revocación durante la descarga
    [Fact]
    public async Task Removing_the_ACE_during_the_download_aborts_the_connection_at_the_next_check()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, z => z with { RecheckEveryFiles = 10 });
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        for (var i = 0; i < 50; i++)
            await FileAsync(host, lucia, docs, $"f{i:00}.txt", [(byte)i]);
        var pablo = await ReaderAsync(host, lucia, docs);
        var ticket = await TicketAsync(host, pablo.Bearer, docs);
        probe.OnOpen = async (number, _) =>
        {
            if (number != 15)
                return;
            var removed = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{docs}/acl/entries/user/{pablo.Id}", null, lucia.Bearer);
            Assert.True(removed.IsSuccessStatusCode);
        };

        await Assert.ThrowsAnyAsync<Exception>(() => DownloadAsync(host, ticket.Url));
        Assert.Equal(20, probe.Opened);
        Assert.Contains((StorageAuditActions.AccessDenied, "Denied"), await AuditAsync(host));
    }

    [Fact]
    public async Task A_missing_Blob_aborts_the_connection_and_is_audited()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        var content = Png(1000, 1);
        await FileAsync(host, lucia, docs, "a.png", content);
        var ticket = await TicketAsync(host, lucia.Bearer, docs);
        await host.Factory.Services.GetRequiredService<IBlobStore>().DeleteAsync(BlobHash.FromBytes(System.Security.Cryptography.SHA256.HashData(content)), default);

        await Assert.ThrowsAnyAsync<Exception>(() => DownloadAsync(host, ticket.Url));
        Assert.Contains((StorageAuditActions.GcBlobMissing, "Failed"), await AuditAsync(host));
    }

    // Escenario: ticket de un solo uso
    [Fact]
    public async Task A_ZIP_ticket_works_once_HEAD_does_not_consume_it_and_Range_is_ignored()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        await FileAsync(host, lucia, docs, "a.png", Png(1000, 1));
        var ticket = await TicketAsync(host, lucia.Bearer, docs);

        var head = await UseAsync(host, ticket.Url, head: true);
        var response = await UseAsync(host, ticket.Url, range: "bytes=999999-");
        using var archive = await ArchiveAsync(response);
        var again = await UseAsync(host, ticket.Url);

        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal("application/zip", head.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment", head.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Null(head.Content.Headers.ContentLength);
        Assert.False(head.Headers.Contains("Accept-Ranges"));
        Assert.Single(archive.Entries);
        await ProblemAsync(again, HttpStatusCode.NotFound, "content_ticket_invalid");
    }

    // Escenario: sin permiso de lectura; y la petición queda auditada
    [Fact]
    public async Task Without_read_the_folder_does_not_exist_a_file_is_not_a_folder_and_the_request_is_audited()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        var file = await FileAsync(host, lucia, docs, "a.png", Png(100, 1));
        await SeedUserAsync(host, "pablo", IdentityRole.User);

        await ProblemAsync(await PostAsync(host, await LoginAsync(host, "pablo"), docs), HttpStatusCode.NotFound, "node_not_found");
        await ProblemAsync(await PostAsync(host, lucia.Bearer, file), HttpStatusCode.BadRequest, "not_a_folder");
        await TicketAsync(host, lucia.Bearer, docs);

        var audit = await AuditAsync(host);
        Assert.Contains((StorageAuditActions.AccessDenied, "Denied"), audit);
        Assert.Equal(1, audit.Count(e => e == ("storage.zip.prepared", "Succeeded")));
    }
}

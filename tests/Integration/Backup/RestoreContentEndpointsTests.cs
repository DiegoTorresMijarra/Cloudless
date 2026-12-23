using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0185: the content of a Version over the same world as the listing of 0184.</summary>
public sealed partial class RestoreEndpointsTests
{
    private const int TenMiB = 10 * 1024 * 1024;

    private static byte[] Bytes(int size, int seed)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static async Task<HttpResponseMessage> ContentAsync(World w, string bearer, Guid version, string? range = null,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/backup/device/restore/content/{version}");
        request.Headers.Authorization = new("Bearer", bearer);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (range is not null) request.Headers.TryAddWithoutValidation("Range", range);
        return await w.Host.SecureClient().SendAsync(request, completion);
    }

    private static async Task<List<(string NodeId, string Count, string Bytes, int Repeat)>> ReadsAsync(World w) =>
        (await InScopeAsync(w.Host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "backup.restore.content_read").ToListAsync()))
        .Select(e =>
        {
            var data = JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("data");
            return (e.NodeId.ToString()!, data.GetProperty("count").GetString()!, data.GetProperty("bytes").GetString()!, e.RepeatCount);
        })
        .ToList();

    // Escenario: descarga completa y reanudacion con Range
    [Fact]
    public async Task A_Version_is_downloaded_whole_and_resumed_with_Range()
    {
        await using var w = await StartAsync();
        var content = Bytes(TenMiB, 1);
        var version = await CommitAsync(w, w.Portatil.Root, "a.txt", content);
        var etag = $"\"sha256:{Convert.ToHexStringLower(SHA256.HashData(content))}\"";

        var whole = await ContentAsync(w, w.Portatil.Bearer, version.VersionId);

        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal((etag, (long?)TenMiB, "application/octet-stream"),
            (whole.Headers.ETag?.Tag, whole.Content.Headers.ContentLength, whole.Content.Headers.ContentType?.ToString()));
        Assert.Equal(("attachment", "a.txt"),
            (whole.Content.Headers.ContentDisposition?.DispositionType, whole.Content.Headers.ContentDisposition?.FileName?.Trim('"')));
        Assert.Equal("nosniff", Assert.Single(whole.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(content, await whole.Content.ReadAsByteArrayAsync());

        var rest = await ContentAsync(w, w.Portatil.Bearer, version.VersionId, "bytes=5242880-");

        Assert.Equal(HttpStatusCode.PartialContent, rest.StatusCode);
        Assert.Equal(new ContentRangeHeaderValue(5242880, TenMiB - 1, TenMiB), rest.Content.Headers.ContentRange);
        Assert.Equal((etag, (long?)(TenMiB - 5242880)), (rest.Headers.ETag?.Tag, rest.Content.Headers.ContentLength));
        Assert.Equal(content[5242880..], await rest.Content.ReadAsByteArrayAsync());
    }

    // Escenario: Version anterior, y un File en la papelera dentro de una raiz activa
    [Fact]
    public async Task A_previous_Version_and_a_File_in_the_trash_are_served_and_it_stays_trashed()
    {
        await using var w = await StartAsync();
        var first = await CommitAsync(w, w.Portatil.Root, "a.txt", "uno"u8.ToArray());
        var second = await CommitAsync(w, w.Portatil.Root, "a.txt", "dos!"u8.ToArray(), day: 2);

        Assert.Equal("uno"u8.ToArray(), await (await ContentAsync(w, w.Portatil.Bearer, first.VersionId)).Content.ReadAsByteArrayAsync());

        await TrashAsync(w, first.NodeId);
        var trashed = await ContentAsync(w, w.Portatil.Bearer, second.VersionId);

        Assert.Equal(HttpStatusCode.OK, trashed.StatusCode);
        Assert.Equal("dos!"u8.ToArray(), await trashed.Content.ReadAsByteArrayAsync());
        var location = await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>().GetNodeLocationAsync(first.NodeId, Ct));
        Assert.Equal(StorageNodeState.Trashed, location!.State);
    }

    // Escenario: rango fuera del contenido; contenido perdido
    [Fact]
    public async Task A_range_past_the_end_is_416_and_a_lost_Blob_is_500()
    {
        await using var w = await StartAsync();
        var content = Bytes(1000, 2);
        var version = await CommitAsync(w, w.Portatil.Root, "a.txt", content);

        var past = await ContentAsync(w, w.Portatil.Bearer, version.VersionId, "bytes=1000-");

        await AssertCodeAsync(past, HttpStatusCode.RequestedRangeNotSatisfiable, "range_not_satisfiable");
        Assert.Equal(new ContentRangeHeaderValue(1000), past.Content.Headers.ContentRange);

        await InScopeAsync(w.Host, async sp =>
        {
            await sp.GetRequiredService<IBlobStore>().DeleteAsync(new BlobHash(Convert.ToHexStringLower(SHA256.HashData(content))), Ct);
            return true;
        });
        await AssertCodeAsync(await ContentAsync(w, w.Portatil.Bearer, version.VersionId), HttpStatusCode.InternalServerError, "blob_missing");
        Assert.Empty(await ReadsAsync(w));
    }

    // Escenarios: Version de otro Dispositivo, de otro usuario, de una raiz retirada, movida fuera, y una que no existe
    [Fact]
    public async Task A_Version_outside_the_active_DeviceRoots_of_the_Device_is_404_and_audited()
    {
        await using var w = await StartAsync();
        var bearer = w.Portatil.Bearer;
        // A contributor of reach (ADR-0033) widens what Authorization lets the Device read, never what it can restore.
        w.Reach.Roots.Add(w.Movil.Root);
        var movil = await CommitAsync(w, w.Movil.Root, "m.txt", "m"u8.ToArray());
        var own = await CommitAsync(w, w.Portatil.Root, "movido.txt", "o"u8.ToArray());
        var ajeno = await InScopeAsync(w.Host, async sp =>
        {
            var marta = (await sp.GetRequiredService<IStorageQueries>().GetNodeLocationAsync(w.Ajeno.Root, Ct))!.OwnerUserId;
            var hash = Convert.ToHexStringLower(SHA256.HashData("x"u8.ToArray()));
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream("x"u8.ToArray()), 1, Ct);
            return Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(AsUser(marta),
                new CommitVersionRequest(w.Ajeno.Root, "x.txt", hash, 1, Source, null), Ct));
        });
        var family = await SharedRootAsync(w, "Familia");
        var old = await CommitAsync(w, family, "v.txt", "v"u8.ToArray());
        await TrashAsync(w, family);
        var personalRoot = (await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>().GetAncestorIdsAsync(w.Portatil.Root, Ct)))[^1];
        var photos = await FolderAsync(w, personalRoot, "Fotos");
        w.Reach.Roots.Add(photos);
        await InScopeAsync(w.Host, async sp =>
        {
            await sp.GetRequiredService<NodeMoves>()
                .UpdateAsync(AsUser(w.Lucia), own.NodeId, new UpdateNodeCommand(null, photos, Confirm: true), null, Ct);
            return true;
        });
        var unknown = Guid.NewGuid();

        foreach (var version in new[] { movil.VersionId, ajeno.VersionId, old.VersionId, own.VersionId, unknown })
            await AssertCodeAsync(await ContentAsync(w, bearer, version), HttpStatusCode.NotFound, "version_not_found");

        var denials = await DenialsAsync(w);
        Assert.Equal(new Guid?[] { movil.NodeId, ajeno.NodeId, old.NodeId, own.NodeId, null }.Order(), denials.Select(d => d.NodeId).Order());
        Assert.All(denials, d => Assert.Equal(("denied", (Guid?)w.Portatil.Id, "backup.restore.content"), (d.Outcome, d.TargetId, d.Operation)));
        Assert.Empty(await ReadsAsync(w));
    }

    [Fact]
    public async Task A_Pwa_Session_is_403_device_session_required_on_the_content()
    {
        await using var w = await StartAsync();
        var version = await CommitAsync(w, w.Portatil.Root, "a.txt", "a"u8.ToArray());

        await AssertCodeAsync(await ContentAsync(w, w.Pwa, version.VersionId), HttpStatusCode.Forbidden, "device_session_required");
    }

    // Escenario: cuatro descargas en curso y una quinta; la puerta se libera al acabar, al cancelar y tras un 416
    [Fact]
    public async Task A_fifth_simultaneous_download_is_429_and_cancelled_and_finished_ones_free_their_slot()
    {
        await using var w = await StartAsync();
        var version = await CommitAsync(w, w.Portatil.Root, "a.txt", Bytes(TenMiB, 3));
        var bearer = w.Portatil.Bearer;
        var held = new List<HttpResponseMessage>();
        // The server writes against the back-pressure of an unread response, so these four stay in progress.
        for (var i = 0; i < 4; i++)
        {
            held.Add(await ContentAsync(w, bearer, version.VersionId, completion: HttpCompletionOption.ResponseHeadersRead));
            Assert.Equal(HttpStatusCode.OK, held[i].StatusCode);
        }

        var fifth = await ContentAsync(w, bearer, version.VersionId);

        await AssertCodeAsync(fifth, HttpStatusCode.TooManyRequests, "too_many_downloads");
        Assert.Equal(TimeSpan.FromSeconds(5), fifth.Headers.RetryAfter?.Delta);
        // A 416 is answered without taking a slot, and another Device has its own.
        await AssertCodeAsync(await ContentAsync(w, bearer, version.VersionId, "bytes=20000000-"), HttpStatusCode.RequestedRangeNotSatisfiable,
            "range_not_satisfiable");

        // One cancelled by the client and one read to the end.
        held[0].Dispose();
        await held[1].Content.ReadAsByteArrayAsync();

        var again = new List<HttpResponseMessage>
        {
            await UntilAcceptedAsync(w, bearer, version.VersionId),
            await UntilAcceptedAsync(w, bearer, version.VersionId),
        };
        await AssertCodeAsync(await ContentAsync(w, bearer, version.VersionId), HttpStatusCode.TooManyRequests, "too_many_downloads");

        foreach (var response in held.Concat(again)) response.Dispose();
    }

    /// <summary>The slot is freed by the server after the client is done with the response: ask again until it is.</summary>
    private static async Task<HttpResponseMessage> UntilAcceptedAsync(World w, string bearer, Guid version)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var response = await ContentAsync(w, bearer, version, completion: HttpCompletionOption.ResponseHeadersRead);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            response.Dispose();
            await Task.Delay(50, timeout.Token);
        }
    }

    [Fact]
    public async Task The_downloads_count_against_the_restore_limit_of_the_Device_not_the_protocol_one()
    {
        await using var w = await StartAsync(new() { ["Backup:RestoreRequestsPerMinute"] = "60", ["Backup:ProtocolRequestsPerMinute"] = "60" });
        var version = await CommitAsync(w, w.Portatil.Root, "a.txt", "abcdef"u8.ToArray());

        for (var i = 0; i < 60; i++)
            Assert.Equal(HttpStatusCode.PartialContent, (await ContentAsync(w, w.Portatil.Bearer, version.VersionId, "bytes=1-2")).StatusCode);
        var limited = await ContentAsync(w, w.Portatil.Bearer, version.VersionId, "bytes=1-2");

        await AssertCodeAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, (await RootsAsync(w, w.Portatil.Bearer)).StatusCode);
    }

    // Escenario: 50 descargas en un minuto dejan una entrada con la suma
    [Fact]
    public async Task Fifty_downloads_leave_one_audit_entry_with_the_count_and_the_bytes()
    {
        await using var w = await StartAsync(new() { ["Audit:PrivilegedAccessAggregationWindow"] = "1.00:00:00" });
        var version = await CommitAsync(w, w.Portatil.Root, "a.txt", Bytes(100, 4));

        for (var i = 0; i < 50; i++)
        {
            var response = await ContentAsync(w, w.Portatil.Bearer, version.VersionId, i % 2 == 0 ? null : "bytes=90-");
            Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
        }

        var entry = Assert.Single(await ReadsAsync(w));
        Assert.Equal((w.Portatil.Root.ToString(), "50", "2750", 50), entry);
    }
}

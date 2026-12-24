using System.Net;
using System.Text.Json;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;
using static DeviceCloud.Unit.Tests.Client.ClientTestKit;

namespace DeviceCloud.Unit.Tests.Client;

/// <summary>Issue 0189, unit layer: routes, serialization, close outcomes, pagination, conditional reads and content resumption.</summary>
public sealed class ProtocolClientTests
{
    private static readonly Guid Run = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Id = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private const string RunJson =
        """{"id":"11111111-1111-1111-1111-111111111111","jobId":"22222222-2222-2222-2222-222222222222","state":"completed_with_errors","planPhase":null,"jobRevision":3,"startedAt":"2026-01-01T00:00:00.000Z","acceptedBatches":1,"acceptedEntries":2}""";

    private const string Hash = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    private static string Line(SentRequest r) => $"{r.Method} {r.Uri.PathAndQuery}";

    [Fact]
    public async Task Each_call_of_the_backup_protocol_has_its_route_and_body()
    {
        var server = new FakeServer(r => r.Uri.AbsolutePath switch
        {
            var p when p.EndsWith("/cancel", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.NoContent),
            var p when p.EndsWith("/manifest", StringComparison.Ordinal) => FakeServer.Json(HttpStatusCode.OK,
                """{"batchId":"22222222-2222-2222-2222-222222222222","entries":[{"index":0,"entryId":null,"result":"unchanged"}],"deletions":[]}"""),
            var p when p.EndsWith("/replans", StringComparison.Ordinal) => FakeServer.Json(HttpStatusCode.OK, """{"result":"upload","uploadId":"u1"}"""),
            var p when p.EndsWith("/complete", StringComparison.Ordinal) => FakeServer.Json(HttpStatusCode.OK,
                """{"runId":"11111111-1111-1111-1111-111111111111","state":"completed","stats":{"seen":1,"unchanged":1,"linked":0,"uploaded":0,"uploadedBytes":0,"linkedBytes":0,"deleted":0,"deletionPending":0,"deletionNotFound":0,"errorsByCode":{},"warningsByCode":{},"skippedChanging":0,"notUploaded":0,"lateCommits":0},"issues":[]}"""),
            _ => FakeServer.Json(HttpStatusCode.OK, RunJson),
        });
        using var channel = Channel(server);
        var client = new BackupProtocolClient(channel);

        var opened = await client.OpenRunAsync(new OpenRunRequest(Id, RunTrigger.Manual), default);
        await client.GetRunAsync(Run, default);
        var batch = await client.SubmitBatchAsync(Run, new ManifestBatchRequest(Id,
            [new ManifestFileEntry("DCIM", "a.jpg", 3, "2026-01-01T00:00:00.000Z", Hash)], []), default);
        var replan = await client.ReplanAsync(Run, new ReplanRequest(Id, 3, "2026-01-01T00:00:00.000Z", Hash), default);
        var report = await client.CompleteAsync(Run, new CompleteRunRequest([new ClientIssue("DCIM", "b.jpg", "file_locked")]), default);
        await client.CancelAsync(Run, new CancelRunRequest(true, "disk"), default);

        var runPath = $"/api/backup/runs/{Run}";
        Assert.Equal(
            ["POST /api/backup/runs", $"GET {runPath}", $"POST {runPath}/manifest", $"POST {runPath}/replans", $"POST {runPath}/complete",
                $"POST {runPath}/cancel"],
            server.Requests.Select(Line));
        Assert.Equal($$"""{"jobId":"{{Id}}","trigger":"manual"}""", server.Requests[0].Body);
        Assert.Contains($$"""{"source":"DCIM","path":"a.jpg","size":3,"mtime":"2026-01-01T00:00:00.000Z","sha256":"{{Hash}}"}""",
            server.Requests[2].Body);
        Assert.Equal("""{"failed":true,"reason":"disk"}""", server.Requests[5].Body);
        Assert.All(server.Requests, r => Assert.Equal("1", r.Header("DeviceCloud-Protocol")));
        Assert.Equal((RunState.CompletedWithErrors, 3), (opened.State, opened.JobRevision));
        Assert.Equal("unchanged", Assert.Single(batch.Entries).Result);
        Assert.Equal("u1", replan.UploadId);
        Assert.Equal((RunState.Completed, 1), (report.State, report.Stats.Unchanged));
    }

    [Fact]
    public async Task Jobs_are_read_conditionally_with_the_ETag_of_the_previous_answer()
    {
        var server = new FakeServer(r =>
        {
            if (r.Header("If-None-Match") == "\"v1\"")
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            var response = FakeServer.Json(HttpStatusCode.OK,
                """{"deviceId":"22222222-2222-2222-2222-222222222222","serverTime":"2026-01-01T00:00:00.000Z","jobs":[],"device":null}""");
            response.Headers.TryAddWithoutValidation("ETag", "\"v1\"");
            return response;
        });
        using var channel = Channel(server);
        var client = new BackupProtocolClient(channel);

        var first = await client.GetJobsAsync(null, default);
        var second = await client.GetJobsAsync(first.ETag, default);

        Assert.Equal(["GET /api/backup/device/jobs", "GET /api/backup/device/jobs"], server.Requests.Select(Line));
        Assert.Equal((false, "\"v1\"", Id), (first.NotModified, first.ETag, first.Value!.DeviceId));
        Assert.True(second.NotModified);
        Assert.Null(second.Value);
        Assert.Equal("\"v1\"", second.ETag);
    }

    public static TheoryData<int, string, ClosePlanOutcome> Closings => new()
    {
        { 202, """{"phase":"linking","linked":10,"remaining":5}""", new ClosePlanOutcome.Linking(10, 5) },
        {
            200, """{"phase":"uploading","pendingUploads":2,"convertedToUpload":1,"deletions":{"trashed":1,"pendingConfirmation":2,"notFound":3}}""",
            new ClosePlanOutcome.Uploading(2, 1, new DeletionSummary(1, 2, 3))
        },
        { 200, """{"phase":"uploading","pendingUploads":0,"convertedToUpload":0}""", new ClosePlanOutcome.Uploading(0, 0, null) },
    };

    [Theory]
    [MemberData(nameof(Closings))]
    public async Task Closing_the_plan_returns_its_phase(int status, string body, ClosePlanOutcome expected)
    {
        var server = new FakeServer(_ => FakeServer.Json((HttpStatusCode)status, body));
        using var channel = Channel(server);

        var outcome = await new BackupProtocolClient(channel).ClosePlanAsync(Run, new ClosePlanRequest(1, 2, 0), default);

        Assert.Equal($"POST /api/backup/runs/{Run}/plan/close", Line(Assert.Single(server.Requests)));
        Assert.Equal("""{"batchCount":1,"entryCount":2,"deletionCount":0}""", server.Requests[0].Body);
        Assert.Equal(expected, outcome);
    }

    [Fact]
    public async Task A_quota_shortfall_and_an_incomplete_plan_are_outcomes_and_other_errors_are_thrown()
    {
        var answers = new Queue<HttpResponseMessage>(
        [
            FakeServer.Problem(HttpStatusCode.InsufficientStorage, "quota_exceeded",
                ""","scopes":[{"scope":"user","requiredBytes":10,"availableBytes":4,"missingBytes":6}]"""),
            FakeServer.Problem(HttpStatusCode.Conflict, "plan_incomplete",
                ""","expected":{"batchCount":1,"entryCount":2,"deletionCount":0},"received":{"batchCount":1,"entryCount":1,"deletionCount":0}"""),
            FakeServer.Problem(HttpStatusCode.Conflict, "run_not_active"),
        ]);
        var server = new FakeServer(_ => answers.Dequeue());
        using var channel = Channel(server);
        var client = new BackupProtocolClient(channel);
        var request = new ClosePlanRequest(1, 2, 0);

        var quota = await client.ClosePlanAsync(Run, request, default);
        var incomplete = await client.ClosePlanAsync(Run, request, default);

        var scope = Assert.Single(Assert.IsType<ClosePlanOutcome.QuotaExceeded>(quota).Scopes);
        Assert.Equal(new QuotaShortfall("user", 10, 4, 6), scope);
        Assert.Equal(new ClosePlanOutcome.Incomplete(request, new ClosePlanRequest(1, 1, 0)), incomplete);
        var error = await Assert.ThrowsAsync<ProtocolException>(() => client.ClosePlanAsync(Run, request, default));
        Assert.Equal("run_not_active", error.Code);
    }

    [Fact]
    public async Task Pending_uploads_are_read_page_by_page()
    {
        static string Page(string id, string? next) =>
            $$"""{"items":[{"entryId":"22222222-2222-2222-2222-222222222222","source":"DCIM","path":"{{id}}","size":1,"sha256":"s","uploadId":"{{id}}"}],"nextCursor":{{JsonSerializer.Serialize(next)}}}""";
        var server = new FakeServer(r => FakeServer.Json(HttpStatusCode.OK,
            r.Uri.Query.Length == 0 ? Page("u1", "c +/=") : Page("u2", null)));
        using var channel = Channel(server);

        var items = new List<string>();
        await foreach (var item in new BackupProtocolClient(channel).ListPendingUploadsAsync(Run, default))
            items.Add(item.UploadId);

        Assert.Equal([$"GET /api/backup/runs/{Run}/uploads", $"GET /api/backup/runs/{Run}/uploads?cursor=c%20%2B%2F%3D"],
            server.Requests.Select(Line));
        Assert.Equal(["u1", "u2"], items);
    }

    [Fact]
    public async Task The_status_of_an_upload_is_read_and_finalizing_it_returns_the_status_after()
    {
        var server = new FakeServer(r => FakeServer.Json(HttpStatusCode.OK, r.Method == HttpMethod.Post
            ? """{"result":"created","versionId":"22222222-2222-2222-2222-222222222222"}"""
            : """{"uploadId":"u/1","state":"committed","offset":3,"size":3,"result":"created"}"""));
        using var channel = Channel(server);
        var client = new BackupProtocolClient(channel);

        var status = await client.GetUploadAsync("u/1", default);
        var finalized = await client.FinalizeUploadAsync("u/1", default);

        Assert.Equal(["GET /api/uploads/u%2F1", "POST /api/uploads/u%2F1/finalize", "GET /api/uploads/u%2F1"], server.Requests.Select(Line));
        Assert.Equal(("committed", 3L, "created"), (status.State, status.Offset, status.Result));
        Assert.Equal(status, finalized);
    }

    [Fact]
    public async Task Roots_listings_Versions_and_the_catalog_have_their_routes_and_listings_follow_the_cursor()
    {
        static string Listing(string name, string? next) =>
            $$"""{"base":{"nodeId":"22222222-2222-2222-2222-222222222222","kind":"folder","path":""},"items":[{"nodeId":"22222222-2222-2222-2222-222222222222","relativePath":"{{name}}","kind":"file","size":1,"sha256":"s","sourceMTime":null,"versionId":null,"versionCount":1,"trashed":false,"trashedAt":null}],"nextCursor":{{JsonSerializer.Serialize(next)}}}""";
        var server = new FakeServer(r => FakeServer.Json(HttpStatusCode.OK, r.Uri.AbsolutePath switch
        {
            "/api/backup/device/restore/roots" =>
                """{"roots":[{"nodeId":"22222222-2222-2222-2222-222222222222","name":"Portátil","spaceId":"22222222-2222-2222-2222-222222222222","spaceName":"Familia","spaceKind":"shared"}]}""",
            "/api/backup/device/restore/listing" => r.Body.Contains("\"cursor\":\"c1\"") ? Listing("b", null) : Listing("a", "c1"),
            "/api/agent-releases" => """{"version":"1.2.0","publishedAt":null,"protocol":null,"packages":[],"signingPublicKey":null}""",
            _ => """{"nodeId":"22222222-2222-2222-2222-222222222222","path":"a","trashed":false,"versions":[{"versionId":"22222222-2222-2222-2222-222222222222","size":1,"sha256":"s","sourceMTime":"2026-01-01T00:00:00.000Z","uploadedAt":"2026-01-01T00:00:00.000Z","isCurrent":true,"deviceId":null}]}""",
        }));
        using var channel = Channel(server);
        var restore = new RestoreClient(channel);

        var roots = await restore.ListRootsAsync(default);
        var names = new List<string>();
        await foreach (var item in restore.ListAsync(new RestoreListingRequest(Id, Recursive: true), default))
            names.Add(item.RelativePath);
        var versions = await restore.ListVersionsAsync(Id, default);
        await restore.ListVersionsAsync(Id, includeTrash: true, default);
        var catalog = await new AgentReleaseClient(channel).GetCatalogAsync(default);

        Assert.Equal(
        [
            "GET /api/backup/device/restore/roots", "POST /api/backup/device/restore/listing", "POST /api/backup/device/restore/listing",
            $"GET /api/backup/device/restore/files/{Id}/versions", $"GET /api/backup/device/restore/files/{Id}/versions?includeTrash=true",
            "GET /api/agent-releases",
        ], server.Requests.Select(Line));
        Assert.Equal("Familia", Assert.Single(roots).SpaceName);
        Assert.Equal(["a", "b"], names);
        Assert.True(Assert.Single(versions).IsCurrent);
        Assert.Equal("1.2.0", catalog.Version);
        Assert.All(server.Requests.Take(5), r => Assert.Equal("1", r.Header("DeviceCloud-Protocol")));
        Assert.Null(server.Requests[5].Header("DeviceCloud-Protocol"));
    }

    private static HttpResponseMessage Content(SentRequest request, string etag)
    {
        var from = request.Header("Range") is { } range ? int.Parse(range["bytes=".Length..^1]) : 0;
        var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("0123456789"u8.ToArray()[from..]),
        };
        if (from > 0)
            response.Content.Headers.ContentRange = new(from, 9, 10);
        response.Headers.TryAddWithoutValidation("ETag", etag);
        return response;
    }

    private static async Task<string> ReadAsync(Stream stream)
    {
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task Content_resumes_with_Range_and_the_same_ETag()
    {
        var server = new FakeServer(r => Content(r, "\"sha256:aa\""));
        using var channel = Channel(server);
        var restore = new RestoreClient(channel);

        var whole = await ReadAsync(await restore.OpenContentAsync(Id, 0, default));
        var rest = await ReadAsync(await restore.OpenContentAsync(Id, 4, default));

        Assert.Equal([null, "bytes=4-"], server.Requests.Select(r => r.Header("Range")));
        Assert.Equal($"/api/backup/device/restore/content/{Id}", server.Requests[0].Uri.AbsolutePath);
        Assert.Equal(("0123456789", "456789"), (whole, rest));
    }

    [Fact]
    public async Task A_resumption_with_another_ETag_is_rejected()
    {
        var etags = new Queue<string>(["\"sha256:aa\"", "\"sha256:bb\""]);
        var server = new FakeServer(r => Content(r, etags.Dequeue()));
        using var channel = Channel(server);
        var restore = new RestoreClient(channel);
        (await restore.OpenContentAsync(Id, 0, default)).Dispose();

        await Assert.ThrowsAsync<InvalidDataException>(() => restore.OpenContentAsync(Id, 4, default));
    }

    [Fact]
    public async Task A_resumption_the_server_answers_from_the_start_is_rejected()
    {
        var server = new FakeServer(_ => FakeServer.Ok());
        using var channel = Channel(server);

        await Assert.ThrowsAsync<InvalidDataException>(() => new RestoreClient(channel).OpenContentAsync(Id, 4, default));
    }

    // Escenario: la restauracion no comparte presupuesto
    [Fact]
    public async Task Downloads_spend_the_content_budget_and_listings_the_backup_budget()
    {
        var server = new FakeServer(r => r.Uri.AbsolutePath switch
        {
            "/api/backup/protocol" => FakeServer.Json(HttpStatusCode.OK,
                """{"current":1,"minimum":1,"supported":[1],"limits":{"requestsPerMinute":10,"restoreRequestsPerMinute":200}}"""),
            "/api/backup/device/restore/roots" => FakeServer.Json(HttpStatusCode.OK, """{"roots":[]}"""),
            _ => Content(r, "\"sha256:aa\""),
        });
        using var channel = Channel(server);
        var restore = new RestoreClient(channel);
        var info = await new BackupProtocolClient(channel).GetProtocolAsync(default);
        using var stop = new CancellationTokenSource();

        var downloads = Enumerable.Range(0, 100).Select(async _ => (await restore.OpenContentAsync(Id, 0, default)).Dispose()).ToArray();
        var listings = Enumerable.Range(0, 20).Select(_ => restore.ListRootsAsync(stop.Token)).ToArray();

        Assert.Equal(200, info.Limits.RestoreRequestsPerMinute);
        Assert.Equal(100, server.Requests.Count(r => r.Uri.AbsolutePath.Contains("/content/")));
        // 80 % of 10 per minute, one of them spent by the protocol request.
        Assert.Equal(7, server.Requests.Count(r => r.Uri.AbsolutePath.EndsWith("/roots", StringComparison.Ordinal)));
        Assert.All(downloads, d => Assert.True(d.IsCompletedSuccessfully));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(listings));
    }
}

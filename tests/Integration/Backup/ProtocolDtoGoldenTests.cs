using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0108: the DTOs serialize to the examples of protocolo-backup.md (golden JSON): camelCase, snake_case enums, UTC dates with
/// milliseconds, nulls written where the document writes them.
/// </summary>
public sealed class ProtocolDtoGoldenTests
{
    private static void AssertGolden(string golden, object dto)
    {
        var actual = JsonNode.Parse(JsonSerializer.Serialize(dto, dto.GetType(), ProtocolJson.Options));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(golden), actual), $"expected {golden}\nactual   {actual!.ToJsonString()}");
    }

    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Device = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Root = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void The_jobs_response_matches_the_document_example()
    {
        var filters = new AgentFilters(["**/*.jpg"], ["**/tmp/**"], null, true);
        var dto = new DeviceJobsResponse(Device, new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.Zero),
        [
            new AgentJob(Job, "Fotos", 3, true, Root, DeleteMode.Propagate,
                new AgentSchedule(ScheduleKind.Interval, 60, null, "Europe/Madrid", true, false),
                [new AgentJobSource("Camara", "/storage/DCIM", filters)], null, false),
        ], new AgentDeviceSettings(2097152));
        AssertGolden($$$"""
        {"deviceId":"{{{Device}}}","serverTime":"2026-11-04T10:00:00.000Z","jobs":[{"id":"{{{Job}}}","name":"Fotos","revision":3,"enabled":true,
         "deviceRootNodeId":"{{{Root}}}","deleteMode":"propagate",
         "schedule":{"kind":"interval","intervalMinutes":60,"cron":null,"timeZone":"Europe/Madrid","wifiOnly":true,"chargingOnly":false},
         "sources":[{"name":"Camara","clientPath":"/storage/DCIM","filters":{"include":["**/*.jpg"],"exclude":["**/tmp/**"],"maxFileSizeBytes":null,"excludeHidden":true}}],
         "filters":null,"runRequested":false}],"device":{"uploadBandwidthLimitBytesPerSecond":2097152}}
        """, dto);
    }

    [Fact]
    public void The_open_run_request_and_the_run_use_snake_case_enums_and_UTC_dates()
    {
        AssertGolden($$"""{"jobId":"{{Job}}","trigger":"scheduled"}""", new OpenRunRequest(Job, RunTrigger.Scheduled));
        AssertGolden($$"""
        {"id":"{{Root}}","jobId":"{{Job}}","state":"planning","planPhase":"open","jobRevision":3,"startedAt":"2026-11-04T10:00:05.123Z","acceptedBatches":0,"acceptedEntries":0}
        """, new RunDto(Root, Job, RunState.Planning, PlanPhase.Open, 3, new DateTimeOffset(2026, 11, 4, 11, 0, 5, 123, TimeSpan.FromHours(1)), 0, 0));
    }

    [Fact]
    public void The_manifest_response_omits_absent_optional_members()
    {
        var entry = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var upload = "q3XbPz0Yb9gQk7mJ2vWc1A";
        AssertGolden($$"""
        {"batchId":"{{Job}}","entries":[{"index":0,"entryId":"{{entry}}","result":"upload","uploadId":"{{upload}}"},
          {"index":1,"entryId":null,"result":"error","code":"invalid_hash"}],
         "deletions":[{"index":0,"entryId":"{{entry}}","result":"ignored_keep_mode"}]}
        """, new ManifestBatchResponse(Job,
            [new FileEntryResult(0, entry, FileEntryResults.Upload, upload), new FileEntryResult(1, null, FileEntryResults.Error, Code: ManifestEntryErrorCodes.InvalidHash)],
            [new DeletionEntryResult(0, entry, DeletionEntryResults.IgnoredKeepMode)]));
    }

    [Fact]
    public void The_manifest_request_deserializes_camelCase_and_keeps_raw_hash_and_mtime()
    {
        var json = $$"""{"batchId":"{{Job}}","entries":[{"source":"Camara","path":"a/b.jpg","size":12,"mtime":"2026-11-04T10:00:00.000Z","sha256":"MD5:xx"}],"deletions":[{"source":"Camara","path":"old.jpg"}]}""";
        var request = JsonSerializer.Deserialize<ManifestBatchRequest>(json, ProtocolJson.Options)!;
        Assert.Equal(Job, request.BatchId);
        Assert.Equal(new ManifestFileEntry("Camara", "a/b.jpg", 12, "2026-11-04T10:00:00.000Z", "MD5:xx"), request.Entries.Single());
        Assert.Equal(new ManifestDeletionEntry("Camara", "old.jpg"), request.Deletions.Single());
    }

    [Fact]
    public void The_protocol_info_matches_the_document_example()
    {
        AssertGolden("""
        {"current":1,"minimum":1,"supported":[1],"limits":{"batchMaxEntries":1000,"batchMaxBytes":1048576,"planMaxEntries":200000,"pathMaxChars":1024,
         "pathMaxSegments":64,"maxFileBytes":10737418240,"maxPatchBytes":67108864,"maxConcurrentUploads":4,"requestsPerMinute":60,
         "tusRequestsPerMinute":600,"runInactivityMinutes":360,"maxRunDays":7,"restoreRequestsPerMinute":600,
         "maxConcurrentRestoreDownloads":4}}
        """, new ProtocolInfo(1, 1, [1], new ProtocolLimits(1000, 1048576, 200000, 1024, 64, 10737418240, 67108864, 4, 60, 600, 360, 7, 600, 4)));
    }

    [Fact]
    public void The_close_responses_and_the_quota_shortfall_use_camelCase()
    {
        AssertGolden("""{"phase":"linking","linked":10,"remaining":5}""", new ClosePlanResponse("linking", 10, 5));
        AssertGolden("""{"phase":"uploading","pendingUploads":3,"convertedToUpload":1,"deletions":{"trashed":2,"pendingConfirmation":0,"notFound":1}}""",
            new ClosePlanResponse("uploading", PendingUploads: 3, ConvertedToUpload: 1, Deletions: new DeletionSummary(2, 0, 1)));
        AssertGolden("""{"scope":"space","requiredBytes":10,"availableBytes":4,"missingBytes":6}""", new QuotaShortfall("space", 10, 4, 6));
    }

    [Fact]
    public void The_run_report_uses_snake_case_states()
    {
        var dto = new RunReport(Job, RunState.CompletedWithErrors,
            new RunStats(1, 2, 3, 4, 5, 6, 0, 0, 0, new Dictionary<string, int> { ["hash_mismatch"] = 1 }, new Dictionary<string, int>(), 0, 0, 0),
            [new RunIssueDto("Camara/a.jpg", "hash_mismatch", IssueSeverity.Error)]);
        var node = JsonNode.Parse(JsonSerializer.Serialize(dto, ProtocolJson.Options))!;
        Assert.Equal("completed_with_errors", (string?)node["state"]);
        Assert.Equal("error", (string?)node["issues"]![0]!["severity"]);
        Assert.Equal(1, (int?)node["stats"]!["errorsByCode"]!["hash_mismatch"]);
    }

    [Fact]
    public void The_constants_are_the_documented_wire_values()
    {
        Assert.Equal("DeviceCloud-Protocol", ProtocolHeaders.Protocol);
        Assert.Equal("DeviceCloud-Protocol-Min", ProtocolHeaders.ProtocolMin);
        Assert.Equal("DeviceCloud-Protocol-Max", ProtocolHeaders.ProtocolMax);
        Assert.Equal("DeviceCloud-Upload-Result", ProtocolHeaders.UploadResult);
        Assert.Equal(["uploadId", "runId", "nodePath", "sha256", "size", "mtime"],
            new[] { TusMetadataKeys.UploadId, TusMetadataKeys.RunId, TusMetadataKeys.NodePath, TusMetadataKeys.Sha256, TusMetadataKeys.Size, TusMetadataKeys.Mtime });
        Assert.Equal(["unchanged", "link", "upload", "error"],
            new[] { FileEntryResults.Unchanged, FileEntryResults.Link, FileEntryResults.Upload, FileEntryResults.Error });
        Assert.Equal(["accepted", "ignored_keep_mode", "ignored_conflicts_with_file", "error"],
            new[] { DeletionEntryResults.Accepted, DeletionEntryResults.IgnoredKeepMode, DeletionEntryResults.IgnoredConflictsWithFile, DeletionEntryResults.Error });
    }
}

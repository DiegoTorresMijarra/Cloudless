using System.Text.Json;
using System.Text.Json.Nodes;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Unit.Tests.ProtocolSamples;

/// <summary>One sample file of the protocol: the messages of one kind, in the order they are written. <c>Bodies</c>, when given, is written instead of the serialized cases.</summary>
internal sealed record ProtocolSample(string FileName, IReadOnlyList<object> Cases, IReadOnlyList<JsonNode>? Bodies = null);

/// <summary>
/// The messages: every DTO, every enumeration value and every optional property both present and absent. All values are fixed.
/// </summary>
internal static class ProtocolMessageSamples
{
    private const string Sha = "sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
    private const string Mtime = "2026-11-19T18:45:12.345Z";
    private const string Source = "Cámara";
    private const string FilePath = "Vacaciones 2026/Niño en la playa \U0001F3D6️.jpg";
    private static readonly DateTimeOffset At = new(2026, 11, 20, 10, 15, 30, 123, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 11, 20, 11, 0, 0, TimeSpan.Zero);

    private static Guid Id(int n) => new($"01964f2a-7c00-7000-8000-{n:x12}");

    public static IReadOnlyList<ProtocolSample> All { get; } =
    [
        new("protocol-info.json",
        [
            new ProtocolInfo(1, 1, [1], new ProtocolLimits(5000, 4_194_304, 2_000_000, 4096, 64, 53_687_091_200, 67_108_864, 4, 600, 6000, 60, 7, 300, 2)),
        ]),
        new("protocol-unsupported.json", [new ProtocolUnsupportedProblem(ProtocolErrorCodes.ProtocolUnsupported, 1, 1)]),
        new("device-jobs-response.json",
        [
            new DeviceJobsResponse(Id(1), At,
            [
                new AgentJob(Id(2), "Fotos del móvil \U0001F4F7", 3, true, Id(3), DeleteMode.Keep,
                    new AgentSchedule(ScheduleKind.Interval, 60, null, "Europe/Madrid", true, false),
                    [new AgentJobSource(Source, "content://com.android.externalstorage.documents/tree/primary%3ADCIM", new AgentFilters(["**/*.jpg"], ["**/.thumbnails/**"], 1_000_000_000, true))],
                    new AgentFilters([], ["**/*.tmp"], null, false), true),
                new AgentJob(Id(4), "Documentos", 1, false, Id(5), DeleteMode.Propagate,
                    new AgentSchedule(ScheduleKind.Cron, null, "0 3 * * *", "Europe/Madrid", false, true),
                    [new AgentJobSource("Documentos", "/storage/emulated/0/Documents", null)], null, false),
            ], new AgentDeviceSettings(1_048_576)),
            new DeviceJobsResponse(Id(1), At, [], new AgentDeviceSettings(null)),
            new DeviceJobsResponse(Id(1), At, []),
        ]),
        new("open-run-request.json", [new OpenRunRequest(Id(2), RunTrigger.Scheduled), new OpenRunRequest(Id(2), RunTrigger.Manual)]),
        new("run.json",
        [
            new RunDto(Id(10), Id(2), RunState.Planning, PlanPhase.Open, 3, At, 0, 0, Resumed: false),
            new RunDto(Id(10), Id(2), RunState.Planning, PlanPhase.Closing, 3, At, 2, 5000, Resumed: true),
            new RunDto(Id(10), Id(2), RunState.Uploading, PlanPhase.Linking, 3, At, 3, 5000),
            new RunDto(Id(10), Id(2), RunState.Completed, null, 3, At, 3, 5000, FinishedAt: Later),
            new RunDto(Id(10), Id(2), RunState.CompletedWithErrors, null, 3, At, 3, 5000, FinishedAt: Later),
            new RunDto(Id(10), Id(2), RunState.Cancelled, null, 3, At, 1, 100, EndReason: "cancelled_by_device", FinishedAt: Later),
            new RunDto(Id(10), Id(2), RunState.Abandoned, null, 3, At, 1, 100, EndReason: "inactivity", FinishedAt: Later),
            new RunDto(Id(10), Id(2), RunState.Failed, null, 3, At, 0, 0, EndReason: ClientIssueCodes.SourceNotFound, FinishedAt: Later),
        ]),
        new("manifest-batch-request.json",
        [
            new ManifestBatchRequest(Id(20),
                [new ManifestFileEntry(Source, FilePath, 3_145_728, Mtime, Sha), new ManifestFileEntry(Source, "vacío.txt", 0, Mtime, Sha)],
                [new ManifestDeletionEntry(Source, "Antiguas/año 2019.png")]),
            new ManifestBatchRequest(Id(21), [], []),
        ]),
        new("manifest-batch-response.json",
        [
            new ManifestBatchResponse(Id(20),
                [
                    new FileEntryResult(0, Id(30), FileEntryResults.Unchanged),
                    new FileEntryResult(1, Id(31), FileEntryResults.Link),
                    new FileEntryResult(2, Id(32), FileEntryResults.Upload, "upl-0001", Warnings: [ManifestEntryErrorCodes.FutureMtime]),
                    new FileEntryResult(3, null, FileEntryResults.Error, Code: ManifestEntryErrorCodes.InvalidPath),
                ],
                [
                    new DeletionEntryResult(0, Id(33), DeletionEntryResults.Accepted),
                    new DeletionEntryResult(1, null, DeletionEntryResults.IgnoredKeepMode),
                    new DeletionEntryResult(2, null, DeletionEntryResults.IgnoredConflictsWithFile),
                    new DeletionEntryResult(3, null, DeletionEntryResults.Error, ManifestEntryErrorCodes.UnknownSource),
                ]),
        ]),
        new("close-plan-request.json", [new ClosePlanRequest(3, 5000, 2)]),
        new("close-plan-response.json",
        [
            new ClosePlanResponse("linking", 1200, 300, 40, 2, new DeletionSummary(5, 1, 0)),
            new ClosePlanResponse("uploading"),
        ]),
        // Travels in the "scopes" extension of the quota_exceeded problem of a plan.
        new("quota-shortfall.json", [new QuotaShortfall("space", 5_000_000_000, 1_000_000_000, 4_000_000_000)]),
        new("pending-uploads-response.json",
        [
            new PendingUploadsResponse([new PendingUploadDto(Id(32), Source, FilePath, 3_145_728, Sha, "upl-0001")], "eyJpIjoxfQ"),
            new PendingUploadsResponse([], null),
        ]),
        // Written by the endpoint; read back into the DTO of the client, which ignores finalName and isCurrent.
        new("upload-status.json",
            [.. ProtocolUploadSamples.Status().Select(b => b.Deserialize<UploadStatusDto>(ProtocolJson.Options)!)],
            ProtocolUploadSamples.Status()),
        new("replan-request.json", [new ReplanRequest(Id(32), 3_200_000, Mtime, Sha)]),
        new("replan-response.json",
        [
            new ReplanResponse(FileEntryResults.Upload, "upl-0002"),
            new ReplanResponse(FileEntryResults.Link),
            new ReplanResponse(FileEntryResults.Error, Code: ProtocolErrorCodes.FileChanging),
        ]),
        new("complete-run-request.json",
        [
            new CompleteRunRequest(
            [
                new ClientIssue(Source, FilePath, ClientIssueCodes.Unreadable),
                new ClientIssue(Source, "", ClientIssueCodes.ClientSourceAccessLost),
            ]),
            new CompleteRunRequest([]),
        ]),
        new("run-report.json",
        [
            new RunReport(Id(10), RunState.CompletedWithErrors,
                new RunStats(5000, 4000, 500, 480, 6_000_000_000, 700_000_000, 5, 1, 0,
                    new Dictionary<string, int> { [ClientIssueCodes.Unreadable] = 2 },
                    new Dictionary<string, int> { [ManifestEntryErrorCodes.FutureMtime] = 1 }, 3, 4, 1),
                [
                    new RunIssueDto($"{Source}/{FilePath}", ClientIssueCodes.Unreadable, IssueSeverity.Error),
                    new RunIssueDto($"{Source}/año nuevo.mp4", ManifestEntryErrorCodes.FutureMtime, IssueSeverity.Warning),
                ]),
        ]),
        new("cancel-run-request.json", [new CancelRunRequest(false, null), new CancelRunRequest(true, ClientIssueCodes.SourceNotFound)]),
        new("restore-roots-response.json",
        [
            new RestoreRootsResponse([new DeviceRootDto(Id(3), "Móvil de Iñaki \U0001F4F1", Id(50), "Familia", "shared")]),
        ]),
        new("restore-listing-request.json",
        [
            new RestoreListingRequest(Id(3)),
            new RestoreListingRequest(Id(3), "Cámara/Vacaciones 2026", true, "2026-11-20T10:15:30.123Z", true, "eyJpIjoxfQ", 500),
        ]),
        new("restore-listing-response.json",
        [
            new RestoreListingResponse(new RestoreBaseDto(Id(3), "deviceroot", ""),
                [
                    new RestoreEntryDto(Id(60), Source, "folder", null, null, null, null, null, false, null),
                    new RestoreEntryDto(Id(61), FilePath, "file", 3_145_728, Sha, At, Id(40), 2, true, Later),
                ], "eyJpIjoyfQ"),
            new RestoreListingResponse(new RestoreBaseDto(Id(60), "folder", Source), [], null),
        ]),
        new("restore-versions-response.json",
        [
            new RestoreVersionsResponse(Id(61), $"{Source}/{FilePath}", false,
            [
                new RestoreVersionDto(Id(40), 3_145_728, Sha, At, Later, true, Id(1)),
                new RestoreVersionDto(Id(42), 3_000_000, Sha, At, At, false, null),
            ]),
        ]),
        new("agent-release-catalog.json", [Catalog(), new AgentReleaseCatalog(null, null, null, [], null)]),
    ];

    private static AgentReleaseCatalog Catalog()
    {
        var hash = "sha256:" + new string('a', 64);
        static string Url(string name) => "/api/agent-releases/packages/" + name;
        return new AgentReleaseCatalog("1.1.0", new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), new(1, 1),
            [
                new("devicecloud-agent-pc", "windows", "x64", "msi", "devicecloud-agent-1.1.0-win-x64.msi", 5000, hash,
                    Url("devicecloud-agent-1.1.0-win-x64.msi"), Url("devicecloud-agent-1.1.0-win-x64.msi.minisig")),
                new("devicecloud-android", "android", "universal", "apk", "devicecloud-android-1.1.0.apk", 4000, hash,
                    Url("devicecloud-android-1.1.0.apk"), Url("devicecloud-android-1.1.0.apk.minisig"), 10100, 29, "AB:CD:EF:01"),
            ], "RWQtest-public-key");
    }
}

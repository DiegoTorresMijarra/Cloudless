using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Application.Versions;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>
/// Issue 0217: the use cases that only the REST API calls refuse a Device before reading anything. Every dependency but the audit and the clock is
/// null, so a use case that touched a repository before refusing would fail with something else.
/// </summary>
public sealed class DeviceSessionRefusalTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly CurrentPrincipal Device =
        new(PrincipalType.Device, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private sealed record Deps(FakeAuditLog Audit, NodeAccessGuard Guard);

    private static readonly Dictionary<string, Func<Deps, CurrentPrincipal, Task>> UseCases = new()
    {
        ["nodes.create-folder"] = (d, p) => Nodes(d).CreateFolderAsync(p, Guid.NewGuid(), "a", null, Ct),
        ["nodes.get"] = (d, p) => Nodes(d).GetAsync(p, Guid.NewGuid(), null, Ct),
        ["nodes.children"] = (d, p) => Nodes(d).ListChildrenAsync(p, Guid.NewGuid(), null, null, null, Ct),
        ["nodes.update"] = (d, p) => new NodeMoves(null!, null!, null!, null!, null!, null!, null!, d.Guard, d.Audit, null!, TimeProvider.System)
            .UpdateAsync(p, Guid.NewGuid(), new UpdateNodeCommand("a", null), null, Ct),
        ["trash.list"] = (d, p) => Trash(d).ListAsync(p, Guid.NewGuid(), null, null, Ct),
        ["trash.restore"] = (d, p) => Trash(d).RestoreAsync(p, Guid.NewGuid(), null, null, Ct),
        ["content.download"] = (d, p) => Content(d).DownloadAsync(p, Guid.NewGuid(), null, null, null, Ct),
        ["content.versions"] = (d, p) => Content(d).ListVersionsAsync(p, Guid.NewGuid(), null, Ct),
        ["versions.restore"] = (d, p) => Versions(d).RestoreAsync(p, Guid.NewGuid(), Guid.NewGuid(), null, Ct),
        ["versions.delete"] = (d, p) => Versions(d).DeleteAsync(p, Guid.NewGuid(), Guid.NewGuid(), true, null, Ct),
        ["purge.node"] = (d, p) => Purge(d).PurgeNodeAsync(p, Guid.NewGuid(), true, null, Ct),
        ["purge.empty"] = (d, p) => Purge(d).EmptyAsync(p, Guid.NewGuid(), true, null, Ct),
        ["search"] = (d, p) => new SearchNodes(null!, null!, null!, d.Guard, null!, null!, null!).SearchAsync(p, Guid.NewGuid(), "a", null, null, null, Ct),
        ["path-lookup"] = (d, p) => new NodePathLookup(null!, null!, d.Guard, null!, null!).LookupAsync(p, Guid.NewGuid(), ["a"], null, Ct),
        ["content.ticket"] = (d, p) => new ContentTickets(null!, null!, null!, null!, d.Guard, null!, null!, null!, null!, d.Audit, TimeProvider.System)
            .IssueAsync(p, Guid.NewGuid(), null, DownloadDisposition.Inline, null, Ct),
        ["zip.ticket"] = (d, p) => new ZipDownloads(null!, null!, d.Guard, null!, null!, null!, null!, null!, d.Audit, TimeProvider.System)
            .IssueAsync(p, Guid.NewGuid(), null, Ct),
        ["thumbnail"] = (d, p) => new NodeThumbnails(null!, null!, null!, null!, d.Guard, d.Audit, TimeProvider.System)
            .GetAsync(p, Guid.NewGuid(), ThumbnailSize.S, null, null, Ct),
        ["spaces.create"] = (d, p) => Spaces(d).CreateAsync(p, new CreateSpaceCommand("a", Guid.NewGuid()), null, Ct),
        ["spaces.list"] = (d, p) => Spaces(d).ListAsync(p, null, null, null, Ct),
        ["spaces.get"] = (d, p) => Spaces(d).GetAsync(p, Guid.NewGuid(), null, Ct),
        ["spaces.update"] = (d, p) => Spaces(d).UpdateAsync(p, Guid.NewGuid(), new UpdateSpaceCommand("a", null), null, Ct),
        ["spaces.quota"] = (d, p) => Spaces(d).SetQuotaAsync(p, Guid.NewGuid(), 1, null, Ct),
        ["spaces.owner"] = (d, p) => Spaces(d).ChangeOwnerAsync(p, Guid.NewGuid(), Guid.NewGuid(), null, Ct),
        ["versioning.space"] = (d, p) => Policies(d).SetSpaceAsync(p, Guid.NewGuid(), new SetVersioningCommand(true, null, null), null, Ct),
        ["versioning.get"] = (d, p) => Policies(d).GetOverrideAsync(p, Guid.NewGuid(), null, Ct),
        ["versioning.set"] = (d, p) => Policies(d).SetOverrideAsync(p, Guid.NewGuid(), new SetVersioningCommand(true, null, null), null, Ct),
        ["versioning.remove"] = (d, p) => Policies(d).RemoveOverrideAsync(p, Guid.NewGuid(), true, null, Ct),
        ["quota.mine"] = (d, p) => new StorageQuotas(null!, null!, null!, null!, null!, null!, null!, d.Audit, TimeProvider.System, null!).GetMyStorageAsync(p, Ct),
    };

    private static NodeUseCases Nodes(Deps d) => new(null!, null!, null!, null!, null!, null!, d.Guard, null!, null!, d.Audit, null!, TimeProvider.System);

    private static NodeTrash Trash(Deps d) => new(null!, null!, null!, null!, d.Guard, null!, null!, null!, d.Audit, null!, TimeProvider.System);

    private static NodeContent Content(Deps d) => new(null!, null!, null!, d.Guard, d.Audit, TimeProvider.System);

    private static VersionManagement Versions(Deps d) =>
        new(null!, null!, null!, null!, null!, null!, null!, null!, d.Guard, d.Audit, null!, TimeProvider.System);

    private static PurgeTrash Purge(Deps d) => new(null!, null!, null!, null!, null!, null!, null!, null!, null!, d.Guard, d.Audit, null!, TimeProvider.System);

    private static SpaceUseCases Spaces(Deps d) => new(null!, null!, null!, null!, null!, null!, null!, d.Guard, d.Audit, null!, TimeProvider.System);

    private static VersioningPolicies Policies(Deps d) => new(null!, null!, null!, null!, null!, null!, d.Guard, null!, d.Audit, TimeProvider.System);

    private static Deps NewDeps()
    {
        var audit = new FakeAuditLog();
        return new Deps(audit, new NodeAccessGuard(null!, audit, TimeProvider.System));
    }

    public static TheoryData<string> Names() => [.. UseCases.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_REST_only_use_case_refuses_a_Device_before_reading_anything(string name)
    {
        var deps = NewDeps();

        var error = await Record.ExceptionAsync(() => UseCases[name](deps, Device));

        Assert.Equal(StorageAuthorizationErrorCodes.SessionKindNotAllowed, Assert.IsType<NodeException>(error).Code);
        AssertDenial(Assert.Single(deps.Audit.Records), Device);
    }

    [Fact]
    public async Task The_adapter_check_refuses_only_a_Device()
    {
        var deps = NewDeps();
        var check = new CheckStorageRestSession(deps.Audit, TimeProvider.System);
        var user = new CurrentPrincipal(PrincipalType.User, Device.UserId, Device.UserId, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), Device.UserId, GlobalRole.User, null, null, null);
        var oauth = user with { SessionKind = SessionKind.OAuthClient };

        Assert.Null(await check.ExecuteAsync(user, "1.2.3.4", Ct));
        Assert.Null(await check.ExecuteAsync(token, "1.2.3.4", Ct));
        Assert.Null(await check.ExecuteAsync(oauth, "1.2.3.4", Ct));
        Assert.Empty(deps.Audit.Records);

        Assert.Equal("session_kind_not_allowed", await check.ExecuteAsync(Device, "1.2.3.4", Ct));
        var record = Assert.Single(deps.Audit.Records);
        AssertDenial(record, Device);
        Assert.Equal("1.2.3.4", record.SourceAddress);
    }

    private static void AssertDenial(AuditRecord record, CurrentPrincipal device)
    {
        Assert.Equal((StorageAuditActions.AccessDenied, AuditOutcome.Denied), (record.Action, record.Outcome));
        Assert.Equal(AuditPrincipal.Device(device.PrincipalId, device.UserId), record.Principal);
        Assert.Null(record.NodeId);
        Assert.Null(record.TargetId);
        Assert.Equal("session_kind_not_allowed", record.Details!["reason"]);
    }
}

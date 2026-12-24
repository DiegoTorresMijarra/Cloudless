using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Application.Directory;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>
/// Issue 0217: the ACL use cases and "shared with me" refuse a Device before reading anything (every dependency but the audit and the clock is null).
/// </summary>
public sealed class DeviceSessionRefusalTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly CurrentPrincipal Device =
        new(PrincipalType.Device, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static readonly Dictionary<string, Func<AclService, Task<string?>>> AclUseCases = new()
    {
        ["get"] = async s => (await s.GetNodeAclAsync(Device, Guid.NewGuid(), Ct)).Error,
        ["set"] = async s => (await s.SetAceAsync(Device, Guid.NewGuid(), "user", Guid.NewGuid(), [], [], null, Ct)).Error,
        ["remove"] = async s => (await s.RemoveAceAsync(Device, Guid.NewGuid(), "user", Guid.NewGuid(), null, Ct)).Error,
        ["inheritance"] = async s => (await s.SetInheritanceAsync(Device, Guid.NewGuid(), false, null, Ct)).Error,
        ["explain"] = async s => (await s.ExplainPermissionsAsync(Device, Guid.NewGuid(), "user", Guid.NewGuid(), Ct)).Error,
        ["mine"] = async s => (await s.GetMyPermissionsAsync(Device, Guid.NewGuid(), Ct)).Error,
    };

    public static TheoryData<string> Names() => [.. AclUseCases.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task An_ACL_use_case_refuses_a_Device_before_reading_anything(string name)
    {
        var audit = new FakeAuditLog();
        var service = new AclService(null!, null!, null!, null!, null!, null!, null!, null!, audit, null!, TimeProvider.System, null!);

        var code = await AclUseCases[name](service);

        Assert.Equal("session_kind_not_allowed", code);
        AssertDenial(Assert.Single(audit.Records), AuthorizationAuditActions.AccessDenied);
    }

    [Fact]
    public async Task Shared_with_me_refuses_a_Device_before_reading_anything()
    {
        var audit = new FakeAuditLog();
        var service = new DirectoryService(null!, null!, null!, null!, null!, null!, null!, null!, audit, TimeProvider.System);

        var result = await service.ListSharedWithMeAsync(Device, null, null, Ct);

        Assert.Equal("session_kind_not_allowed", result.Error);
        AssertDenial(Assert.Single(audit.Records), StorageAuditActions.AccessDenied);
    }

    [Fact]
    public async Task The_adapter_check_refuses_only_a_Device()
    {
        var audit = new FakeAuditLog();
        var check = new CheckAuthorizationRestSession(audit, TimeProvider.System);
        var user = new CurrentPrincipal(PrincipalType.User, Device.UserId, Device.UserId, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), Device.UserId, GlobalRole.User, null, null, null);

        Assert.Null(await check.ExecuteAsync(user, "1.2.3.4", Ct));
        Assert.Null(await check.ExecuteAsync(token, "1.2.3.4", Ct));
        Assert.Empty(audit.Records);

        Assert.Equal("session_kind_not_allowed", await check.ExecuteAsync(Device, "1.2.3.4", Ct));
        var record = Assert.Single(audit.Records);
        AssertDenial(record, AuthorizationAuditActions.AccessDenied);
        Assert.Equal("1.2.3.4", record.SourceAddress);
    }

    private static void AssertDenial(AuditRecord record, string action)
    {
        Assert.Equal((action, AuditOutcome.Denied), (record.Action, record.Outcome));
        Assert.Equal(AuditPrincipal.Device(Device.PrincipalId, Device.UserId), record.Principal);
        Assert.Null(record.NodeId);
        Assert.Null(record.TargetId);
        Assert.Equal("session_kind_not_allowed", record.Details!["reason"]);
    }
}

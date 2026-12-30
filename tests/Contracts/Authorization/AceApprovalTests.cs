using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Application.Approvals;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Application.Settings;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>Issue 0287 (server): <c>authorization.set_ace</c> and <c>authorization.remove_ace</c> as approvable operations.</summary>
public sealed class AceApprovalTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();
    private readonly MemoryRig _rig;

    public AceApprovalTests() => _rig = new MemoryRig(_world);

    private Guid Fotos => _world["Lucía/Fotos"];

    private Guid Id(string user) => _world.Named(user);

    private CurrentPrincipal Pwa(string user) =>
        new(PrincipalType.User, Id(user), Id(user), _world.Roles[Id(user)], null, Guid.NewGuid(), SessionKind.Pwa);

    private CurrentPrincipal Ai(string user, string scope) =>
        new(PrincipalType.Token, Guid.NewGuid(), Id(user), _world.Roles[Id(user)],
            new TokenScope([_world[scope]], ["read", "write"]), null, null);

    private Guid Group(string name, params string[] members)
    {
        var id = _world.Group(members);
        _world.GroupNames[id] = name;
        return id;
    }

    private SetAceApproval Set(AclService? acl = null) => new(_rig.Storage, new InMemoryIdentityQueries(_world), _rig.Service, _rig.Acls, _rig.Groups, acl ?? _rig.AclUseCases);

    private RemoveAceApproval Remove() => new(_rig.Storage, new InMemoryIdentityQueries(_world), _rig.Service, _rig.Acls, _rig.Groups, _rig.AclUseCases);

    private JsonElement Params(string name, string type = "user", string[]? allow = null, string[]? deny = null, Guid? node = null) =>
        JsonSerializer.SerializeToElement(new { nodeId = node ?? Fotos, principal = new { type, name }, allow = allow ?? ["read"], deny = deny ?? [] });

    private JsonElement RemoveParams(string name, string type = "user") =>
        JsonSerializer.SerializeToElement(new { nodeId = Fotos, principal = new { type, name }, remove = true });

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Both_are_approval_only_and_need_the_password_again()
    {
        IApprovalOperation set = Set(), remove = Remove();

        Assert.Equal(("authorization.set_ace", ApprovalOperationKind.ApprovalOnly, true), (set.Operation, set.Kind, set.RequiresReauthentication));
        Assert.Equal(("authorization.remove_ace", ApprovalOperationKind.ApprovalOnly, true), (remove.Operation, remove.Kind, remove.RequiresReauthentication));
    }

    [Fact]
    public async Task A_request_over_a_readable_Node_is_prepared_with_the_name_as_text_of_the_AI()
    {
        Group("Familia", "pablo");

        var result = Assert.IsType<ApprovalPreparation.Ok>(await Set().PrepareAsync(Ai("lucia", "Lucía/Fotos"), Params("Familia", "group"), Ct));

        Assert.Equal([Fotos], result.TargetNodeIds);
        Assert.Equal("Dar a «Familia» (grupo) los permisos Ver y descargar sobre «Fotos»", result.Summary);
        Assert.Contains("Familia", result.AiText!.ToJson().GetRawText());
    }

    [Fact]
    public async Task A_Node_out_of_the_scope_of_the_AI_is_not_found()
    {
        var result = await Set().PrepareAsync(Ai("lucia", "Lucía/Docs"), Params("pablo"), Ct);

        Assert.Equal("node_not_found", Assert.IsType<ApprovalPreparation.Rejected>(result).Code);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("group")]
    public async Task Asking_answers_the_same_whether_the_principal_exists_or_not(string type)
    {
        Group("pepe", "pablo");
        var ai = Ai("lucia", "Lucía/Fotos");

        var real = Assert.IsType<ApprovalPreparation.Ok>(await Set().PrepareAsync(ai, Params(type == "user" ? "pablo" : "pepe", type), Ct));
        var none = Assert.IsType<ApprovalPreparation.Ok>(await Set().PrepareAsync(ai, Params(type == "user" ? "nadie" : "nada", type), Ct));

        Assert.Equal(real.Targets.GetRawText(), none.Targets.GetRawText());
        Assert.Equal(real.TargetNodeIds, none.TargetNodeIds);
        Assert.Equal(real.Summary.Replace(type == "user" ? "pablo" : "pepe", "X"), none.Summary.Replace(type == "user" ? "nadie" : "nada", "X"));
    }

    [Theory]
    [InlineData("""{"principal":{"type":"user","name":"pablo"},"allow":["read"]}""", "invalid_request")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"allow":["read"],"extra":1}""", "invalid_request")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":""},"allow":["read"]}""", "invalid_request")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo","id":"x"},"allow":["read"]}""", "invalid_request")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"allow":["read"],"remove":true}""", "invalid_request")]
    [InlineData("""{"nodeId":"$","principal":{"type":"token","name":"pablo"},"allow":["read"]}""", "invalid_principal_type")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"allow":["fly"]}""", "invalid_action")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"allow":["read","read"]}""", "invalid_action")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"allow":["read"],"deny":["read"]}""", "conflicting_flags")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"}}""", "empty_ace")]
    public async Task A_wrong_set_request_is_rejected(string json, string code)
    {
        var result = await Set().PrepareAsync(Ai("lucia", "Lucía/Fotos"), Json(json.Replace("$", Fotos.ToString())), Ct);

        Assert.Equal(code, Assert.IsType<ApprovalPreparation.Rejected>(result).Code);
    }

    [Theory]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"allow":["read"]}""")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"deny":[]}""")]
    [InlineData("""{"nodeId":"$","principal":{"type":"user","name":"pablo"},"remove":false}""")]
    public async Task A_removal_takes_no_actions(string json)
    {
        var result = await Remove().PrepareAsync(Ai("lucia", "Lucía/Fotos"), Json(json.Replace("$", Fotos.ToString())), Ct);

        Assert.Equal("invalid_request", Assert.IsType<ApprovalPreparation.Rejected>(result).Code);
    }

    [Fact]
    public async Task The_view_shows_who_it_is_the_ACE_today_and_tomorrow_and_the_folder()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Write);

        var view = (await Set().DescribeAsync(Pwa("lucia"), Params("PABLO", allow: ["read", "share"]), Ct)).Content;

        var principal = view.GetProperty("principal");
        Assert.Equal<(string?, string?, string?, bool)>(("user", "pablo", "User pablo", true), (principal.GetProperty("type").GetString(), principal.GetProperty("name").GetString(),
            principal.GetProperty("displayName").GetString(), principal.GetProperty("exists").GetBoolean()));
        var target = Assert.Single(view.GetProperty("targets").EnumerateArray().ToArray());
        Assert.Equal<(string?, string?)>(("target", "Fotos"), (target.GetProperty("role").GetString(), target.GetProperty("name").GetString()));
        var details = view.GetProperty("details").EnumerateArray().ToDictionary(d => d.GetProperty("label").GetString()!, d => d.GetProperty("value").GetString());
        Assert.Equal("Permite: Ver y descargar, Crear y modificar", details["Permisos actuales"]);
        Assert.False(details.ContainsKey("Permisos nuevos"));
        Assert.Equal("""{"allow":["read","share"],"deny":[]}""", view.GetProperty("permissions").GetRawText());
        var warnings = view.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        Assert.Equal(["Podrá compartirlo con otras personas.", "Se le quita acceso."], warnings);
    }

    [Fact]
    public async Task The_view_of_a_group_counts_its_members_and_the_one_of_a_stranger_says_it_does_not_exist()
    {
        Group("Familia", "pablo", "admin");

        var group = await Set().DescribeAsync(Pwa("lucia"), Params("familia", "group"), Ct);
        var none = await Set().DescribeAsync(Pwa("lucia"), Params("nadie"), Ct);

        Assert.Equal("2", Details(group.Content)["Miembros del grupo"]);
        Assert.Equal("Familia", group.Content.GetProperty("principal").GetProperty("name").GetString());
        Assert.False(none.Content.GetProperty("principal").GetProperty("exists").GetBoolean());
        Assert.Matches("^[0-9a-f]{64}$", none.ViewHash);
        Assert.NotEqual(group.ViewHash, none.ViewHash);
    }

    [Fact]
    public async Task Who_cannot_share_the_Node_does_not_see_its_ACE()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read);

        var view = (await Set().DescribeAsync(Pwa("pablo"), Params("admin"), Ct)).Content;

        Assert.DoesNotContain("Permisos actuales", view.GetRawText());
    }

    [Fact]
    public async Task Executing_sets_the_ACE_and_the_public_result_names_only_the_Node()
    {
        var familia = Group("Familia", "pablo");

        var result = await Set().ExecuteAsync(Pwa("lucia"), Params("Familia", "group"), Ct);

        var public_ = Assert.IsType<ApprovalExecution.Succeeded>(result).Public;
        Assert.Equal(["nodeId"], public_.EnumerateObject().Select(p => p.Name));
        var ace = Assert.Single(_world.Acls[Fotos].Aces);
        Assert.Equal((AcePrincipal.Group(familia), NodeActions.Read), (ace.Principal, ace.Allow));
    }

    [Fact]
    public async Task Executing_a_removal_removes_the_ACE()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read);

        var result = await Remove().ExecuteAsync(Pwa("lucia"), RemoveParams("pablo"), Ct);

        Assert.IsType<ApprovalExecution.Succeeded>(result);
        Assert.False(_world.Acls.ContainsKey(Fotos));
    }

    [Theory]
    [InlineData("nadie", "principal_not_found")]
    [InlineData("lucia", "ace_affects_self")]
    public async Task The_rules_of_the_use_case_are_the_codes_of_the_failure(string name, string code)
    {
        var result = await Set().ExecuteAsync(Pwa("lucia"), Params(name), Ct);

        Assert.Equal(code, Assert.IsType<ApprovalExecution.Failed>(result).Code);
        Assert.False(_world.Acls.ContainsKey(Fotos));
    }

    [Theory]
    [InlineData("pablo")]
    [InlineData("nadie")]
    public async Task An_approver_who_may_not_share_gets_the_same_failure_whether_the_principal_exists_or_not(string name)
    {
        var result = await Set().ExecuteAsync(Pwa("admin2"), Params(name), Ct);

        Assert.Equal("node_action_denied", Assert.IsType<ApprovalExecution.Failed>(result).Code);
    }

    [Fact]
    public async Task A_limited_share_cannot_grant_more_than_it_has()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await Set().ExecuteAsync(Pwa("pablo"), Params("admin", allow: ["read", "write"]), Ct);

        Assert.Equal("share_exceeds_own_permissions", Assert.IsType<ApprovalExecution.Failed>(result).Code);
        Assert.Single(_world.Acls[Fotos].Aces);
    }

    [Fact]
    public async Task An_ACL_changed_after_the_check_of_the_fingerprint_is_not_overwritten()
    {
        var operation = Set();
        var before = await operation.FingerprintAsync(Params("pablo"), Ct);
        await _rig.AclUseCases.SetAceAsync(Pwa("lucia"), Fotos, "user", Id("admin"), ["read"], [], Ct);

        var result = await operation.ExecuteAsync(Pwa("lucia"), Params("pablo"), Ct);

        Assert.Equal("approval_target_changed", Assert.IsType<ApprovalExecution.Failed>(result).Code);
        Assert.Single(_world.Acls[Fotos].Aces);
        Assert.NotEqual(before.GetRawText(), (await Set().FingerprintAsync(Params("pablo"), Ct)).GetRawText());
    }

    [Fact]
    public async Task Cancelling_right_after_the_commit_still_succeeds_with_its_audit_and_event()
    {
        using var source = new CancellationTokenSource();
        var audit = new CancellableAudit();
        var events = new CancellableEvents();
        var acl = new AclService(_rig.Storage, new InMemoryIdentityQueries(_world), _rig.Acls, _rig.Groups, _rig.Assignments,
            new InMemoryUnitOfWork(), new FixedSettings(new AuthorizationSettingsSnapshot()), _rig.Cache, audit, events, TimeProvider.System,
            _rig.Service, new CancelAtCommit(source));

        var result = await Set(acl).ExecuteAsync(Pwa("lucia"), Params("pablo"), source.Token);

        Assert.IsType<ApprovalExecution.Succeeded>(result);
        Assert.Contains(audit.Records, r => r.Action == "authorization.ace.set");
        Assert.Single(events.Published);
    }

    [Theory]
    [InlineData("ace_affects_self", "lucia", "set")]
    [InlineData("principal_not_found", "nadie", "set")]
    [InlineData("ace_not_found", "admin", "remove")]
    public async Task A_failure_that_tells_that_the_principal_exists_is_hidden_from_the_AI(string code, string name, string kind)
    {
        var result = kind == "set"
            ? await Set().ExecuteAsync(Pwa("lucia"), Params(name), Ct)
            : await Remove().ExecuteAsync(Pwa("lucia"), RemoveParams(name), Ct);

        var failed = Assert.IsType<ApprovalExecution.Failed>(result);
        Assert.Equal((code, true), (failed.Code, failed.HiddenFromRequester));
    }

    [Fact]
    public async Task A_share_over_the_own_permissions_is_hidden_from_the_AI()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await Set().ExecuteAsync(Pwa("pablo"), Params("admin", allow: ["read", "write"]), Ct);

        var failed = Assert.IsType<ApprovalExecution.Failed>(result);
        Assert.Equal(("share_exceeds_own_permissions", true), (failed.Code, failed.HiddenFromRequester));
    }

    [Theory]
    [InlineData("pablo")]
    [InlineData("nadie")]
    public async Task A_failure_that_does_not_depend_on_the_principal_stays_visible(string name)
    {
        var result = await Set().ExecuteAsync(Pwa("admin2"), Params(name), Ct);

        var failed = Assert.IsType<ApprovalExecution.Failed>(result);
        Assert.Equal(("node_action_denied", false), (failed.Code, failed.HiddenFromRequester));
    }

    [Fact]
    public async Task The_folder_of_the_view_has_its_whole_path_with_the_unreadable_part_elided()
    {
        _world.Grant("Lucía/Fotos/2026", AcePrincipal.User(Id("pablo")), NodeActions.Read);

        async Task<string?> PathFor(string user) => (await Set().DescribeAsync(Pwa(user), Params("admin", node: _world["Lucía/Fotos/2026"]), Ct))
            .Content.GetProperty("targets")[0].GetProperty("path").GetString();

        Assert.Equal("Lucía/Fotos/2026", await PathFor("lucia"));
        Assert.Equal("…/2026", await PathFor("pablo"));
    }

    [Fact]
    public async Task The_members_of_a_group_are_one_of_the_details()
    {
        Group("Familia", "pablo", "admin");

        var view = (await Set().DescribeAsync(Pwa("lucia"), Params("familia", "group"), Ct)).Content;

        Assert.False(view.TryGetProperty("members", out _));
        Assert.Equal("2", Details(view)["Miembros del grupo"]);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("remove")]
    public async Task A_deny_that_goes_away_is_warned(string kind)
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read, NodeActions.Write);

        var view = kind == "set"
            ? (await Set().DescribeAsync(Pwa("lucia"), Params("pablo"), Ct)).Content
            : (await Remove().DescribeAsync(Pwa("lucia"), RemoveParams("pablo"), Ct)).Content;

        var warnings = view.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        Assert.Contains("Se quita una denegación: puede ganar acceso por una carpeta superior o por un grupo.", warnings);
    }

    [Fact]
    public async Task A_removal_warns_that_the_inherited_permissions_will_apply()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read);

        var view = (await Remove().DescribeAsync(Pwa("lucia"), RemoveParams("pablo"), Ct)).Content;

        var warnings = view.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        Assert.Equal(["Se le quita acceso.", "Pasarán a valer los permisos heredados."], warnings);
    }

    [Fact]
    public async Task A_file_is_rejected_when_asking()
    {
        var file = _world.File("Lucía/Fotos/a.jpg");

        var result = await Set().PrepareAsync(Ai("lucia", "Lucía/Fotos"), Params("pablo", node: file), Ct);

        Assert.Equal("not_a_folder", Assert.IsType<ApprovalPreparation.Rejected>(result).Code);
    }

    private static Dictionary<string, string?> Details(JsonElement view) =>
        view.GetProperty("details").EnumerateArray().ToDictionary(d => d.GetProperty("label").GetString()!, d => d.GetProperty("value").GetString());

    private sealed class CancelAtCommit(CancellationTokenSource source) : IAclMutationHook
    {
        public Task ReachedAsync(AclMutationPoint point, Guid nodeId, CancellationToken ct)
        {
            if (point == AclMutationPoint.BeforeCommit)
                source.Cancel();
            return Task.CompletedTask;
        }
    }

    private sealed class CancellableAudit : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private sealed class CancellableEvents : IAuthorizationEventPublisher
    {
        public List<IAuthorizationEvent> Published { get; } = [];

        public Task PublishAsync(IAuthorizationEvent @event, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Published.Add(@event);
            return Task.CompletedTask;
        }
    }
}

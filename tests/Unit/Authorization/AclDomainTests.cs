using CsCheck;
using DeviceCloud.Authorization.Domain;
using Xunit;
using ContractActions = DeviceCloud.Authorization.Contracts.NodeActions;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0074 (ADR-0017, domain layer): ACE, NodeAcl, groups, admin assignments and templates.</summary>
public class AclDomainTests
{
    private static readonly Guid Pablo = Guid.NewGuid();
    private static readonly Guid Familia = Guid.NewGuid();

    private static string CodeOf(Action act) => Assert.Throws<AuthorizationDomainException>(act).Code;

    // --- NodeActions ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Bits_are_the_fixed_schema_values_of_the_module_document()
    {
        Assert.Equal(1, (int)NodeActions.Read);
        Assert.Equal(2, (int)NodeActions.Write);
        Assert.Equal(4, (int)NodeActions.Delete);
        Assert.Equal(8, (int)NodeActions.Restore);
        Assert.Equal(16, (int)NodeActions.Move);
        Assert.Equal(32, (int)NodeActions.History);
        Assert.Equal(64, (int)NodeActions.Share);
        Assert.Equal(128, (int)NodeActions.Admin);
        Assert.Equal(256, (int)NodeActions.BackupManage);
        Assert.Equal(512, (int)NodeActions.TokenIssue);
    }

    [Fact]
    public void Every_catalogue_name_round_trips_and_matches_the_Contracts_catalogue()
    {
        Assert.Equal(ContractActions.All, NodeActionCatalog.Names);
        foreach (var name in ContractActions.All)
        {
            var action = NodeActionCatalog.Parse(name);
            Assert.Equal(name, NodeActionCatalog.NameOf(action));
            Assert.Equal(ContractActions.IsSensitive(name), NodeActionCatalog.IsSensitive(action));
        }
        Assert.Equal(10, NodeActionCatalog.Singles.Distinct().Count());
        Assert.Equal(NodeActions.Share | NodeActions.Admin | NodeActions.TokenIssue, NodeActionCatalog.SensitiveActions);
    }

    [Theory]
    [InlineData("purge")]
    [InlineData("Read")]
    [InlineData("")]
    public void An_unknown_action_name_is_rejected_with_invalid_action(string name) =>
        Assert.Equal("invalid_action", CodeOf(() => NodeActionCatalog.Parse(name)));

    // --- Ace -----------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_allow_of_write_does_not_grant_read()
    {
        var ace = Ace.Create(AcePrincipal.Group(Familia), NodeActions.Write, NodeActions.None);

        Assert.False(ace.Grants(NodeActions.Read));
        Assert.True(ace.Grants(NodeActions.Write));
    }

    [Theory]
    [InlineData(0, 0, "empty_ace")]
    [InlineData(1, 1, "conflicting_flags")]
    [InlineData(3, 2, "conflicting_flags")]
    public void An_empty_or_contradictory_ACE_is_rejected(int allow, int deny, string code) =>
        Assert.Equal(code, CodeOf(() => Ace.Create(AcePrincipal.User(Pablo), (NodeActions)allow, (NodeActions)deny)));

    [Fact]
    public void An_ACE_with_bits_outside_the_catalogue_is_rejected() =>
        Assert.Equal("invalid_action", CodeOf(() => Ace.Create(AcePrincipal.User(Pablo), (NodeActions)1024, NodeActions.None)));

    // --- NodeAcl -------------------------------------------------------------------------------------------------------------------------------

    private static Ace Allow(Guid user, NodeActions a) => Ace.Create(AcePrincipal.User(user), a, NodeActions.None);

    [Fact]
    public void One_ACE_per_principal_replaces_and_the_limit_rejects_a_third_principal()
    {
        var acl = new NodeAcl(Guid.NewGuid(), Guid.NewGuid());
        var other = Guid.NewGuid();
        acl.PutAce(Allow(Pablo, NodeActions.Read), 2);
        acl.PutAce(Allow(other, NodeActions.Read), 2);
        var before = acl.Version;

        acl.PutAce(Allow(Pablo, NodeActions.Write), 2);

        Assert.Equal(2, acl.Aces.Count);
        Assert.True(acl.Version > before);
        Assert.Equal(NodeActions.Write, acl.Aces.Single(a => a.Principal == AcePrincipal.User(Pablo)).Allow);
        Assert.Equal("acl_too_large", CodeOf(() => acl.PutAce(Allow(Guid.NewGuid(), NodeActions.Read), 2)));
        Assert.Equal(2, acl.Aces.Count);
    }

    [Fact]
    public void Removing_an_absent_ACE_is_ace_not_found_and_does_not_change_the_version()
    {
        var acl = new NodeAcl(Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal("ace_not_found", CodeOf(() => acl.RemoveAce(AcePrincipal.User(Pablo))));
        Assert.Equal(0, acl.Version);
    }

    [Fact]
    public void The_inheritance_mark_is_rejected_on_a_file_and_on_the_Space_root()
    {
        var acl = new NodeAcl(Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal("not_a_folder", CodeOf(() => acl.SetInheritanceCut(AclNodeKind.File, isSpaceRoot: false)));
        Assert.Equal("inheritance_not_applicable", CodeOf(() => acl.SetInheritanceCut(AclNodeKind.Folder, isSpaceRoot: true)));
        Assert.False(acl.InheritanceCut);
        Assert.Equal(0, acl.Version);
    }

    [Theory]
    [InlineData(AclNodeKind.Folder)]
    [InlineData(AclNodeKind.DeviceRoot)]
    public void The_inheritance_mark_is_accepted_on_a_Folder_or_DeviceRoot(AclNodeKind kind)
    {
        var acl = new NodeAcl(Guid.NewGuid(), Guid.NewGuid());

        acl.SetInheritanceCut(kind, isSpaceRoot: false);

        Assert.True(acl.InheritanceCut);
        Assert.False(acl.IsEmpty);
        acl.ClearInheritanceCut();
        Assert.True(acl.IsEmpty);
    }

    [Fact]
    public void Version_strictly_rises_and_IsEmpty_means_no_ACEs_and_no_mark_after_any_sequence()
    {
        var gen = Gen.Int[0, 5].Select(Gen.Int[0, 3]).List[0, 40];
        gen.Sample(ops =>
        {
            var acl = new NodeAcl(Guid.NewGuid(), Guid.NewGuid());
            var users = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var (op, u) in ops)
            {
                var before = acl.Version;
                try
                {
                    switch (op)
                    {
                        case 0 or 1: acl.PutAce(Allow(users[u], NodeActions.Read), 3); break;
                        case 2: acl.RemoveAce(AcePrincipal.User(users[u])); break;
                        case 3: acl.SetInheritanceCut(AclNodeKind.Folder, false); break;
                        case 4: acl.ClearInheritanceCut(); break;
                        default: acl.SetInheritanceCut(AclNodeKind.File, false); break;
                    }
                    if (acl.Version <= before) return false;
                }
                catch (AuthorizationDomainException)
                {
                    if (acl.Version != before) return false;
                }
                if (acl.IsEmpty != (acl.Aces.Count == 0 && !acl.InheritanceCut)) return false;
            }
            return true;
        }, iter: 300);
    }

    // --- UserGroup -----------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    public void An_empty_or_control_character_group_name_is_invalid(string name) =>
        Assert.Equal("invalid_group_name", CodeOf(() => UserGroup.Create(Guid.NewGuid(), name, null)));

    [Fact]
    public void A_group_name_of_65_characters_is_invalid_and_of_64_is_valid()
    {
        Assert.Equal("invalid_group_name", CodeOf(() => UserGroup.Create(Guid.NewGuid(), new string('a', 65), null)));
        Assert.Equal(new string('a', 64), UserGroup.Create(Guid.NewGuid(), new string('a', 64), null).Name);
    }

    [Fact]
    public void The_group_name_is_stored_in_NFC_and_normalized_in_upper_invariant()
    {
        var group = UserGroup.Create(Guid.NewGuid(), "Café familia", Guid.NewGuid());

        Assert.Equal("Café familia", group.Name);
        Assert.Equal("CAFÉ FAMILIA", group.NormalizedName);
    }

    // --- AdminAssignment -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_assignment_needs_an_admin_and_a_user_target()
    {
        Assert.Equal("not_an_admin", CodeOf(() => AdminAssignment.Create(Pablo, AccessRole.User, AdminTargetType.Space, Guid.NewGuid(), null, AdminAssignmentOrigin.Manual)));
        Assert.Equal("not_an_admin", CodeOf(() => AdminAssignment.Create(Pablo, AccessRole.Superadmin, AdminTargetType.Space, Guid.NewGuid(), null, AdminAssignmentOrigin.Manual)));
        Assert.Equal("target_not_assignable", CodeOf(() => AdminAssignment.Create(Pablo, AccessRole.Admin, AdminTargetType.User, Guid.NewGuid(), AccessRole.Admin, AdminAssignmentOrigin.Manual)));
        Assert.Equal("target_not_assignable", CodeOf(() => AdminAssignment.Create(Pablo, AccessRole.Admin, AdminTargetType.User, Guid.NewGuid(), null, AdminAssignmentOrigin.Manual)));

        var ok = AdminAssignment.Create(Pablo, AccessRole.Admin, AdminTargetType.User, Familia, AccessRole.User, AdminAssignmentOrigin.CreatedByAdmin);
        Assert.Equal(AdminAssignmentOrigin.CreatedByAdmin, ok.Origin);
        Assert.NotNull(AdminAssignment.Create(Pablo, AccessRole.Admin, AdminTargetType.Space, Familia, null, AdminAssignmentOrigin.Manual));
    }

    // --- Templates -----------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Templates_have_the_contents_of_the_module_document()
    {
        Assert.Equal(NodeActions.Read | NodeActions.History, AclTemplates.Reader);
        Assert.Equal(AclTemplates.Reader | NodeActions.Write | NodeActions.Delete | NodeActions.Restore | NodeActions.Move, AclTemplates.Editor);
        Assert.Equal(NodeActionCatalog.All, AclTemplates.Manager);
        Assert.Equal(NodeActions.None, AclTemplates.Editor & NodeActionCatalog.SensitiveActions);
        Assert.Equal(["Lector", "Editor", "Gestor"], AclTemplates.ByName.Keys);
    }
}

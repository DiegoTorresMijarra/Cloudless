using DeviceCloud.Authorization.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0075, domain layer (ADR-0017): the Gherkin scenarios and the four truth tables of authorization.md 5.2, row by row.</summary>
public class AccessEvaluatorTests
{
    private static readonly Guid Owner = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Pablo = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid Family = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid Cousins = Guid.Parse("00000000-0000-0000-0000-0000000000c2");

    private static Guid N(int i) => new(i, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);

    private static Ace UserAce(Guid user, NodeActions allow, NodeActions deny = NodeActions.None) => Ace.Create(AcePrincipal.User(user), allow, deny);

    private static Ace GroupAce(Guid group, NodeActions allow, NodeActions deny = NodeActions.None) => Ace.Create(AcePrincipal.Group(group), allow, deny);

    private static PathNode Node(int i, bool cut = false, params Ace[] aces) => new(N(i), cut, aces);

    /// <summary>Path from the evaluated Node (index 0) to the root.</summary>
    private static EvaluationInput Input(NodeActions action, params PathNode[] path) => new()
    {
        Action = action,
        UserId = Pablo,
        OwnerUserId = Owner,
        GroupIds = new HashSet<Guid> { Family, Cousins },
        Path = path,
    };

    private static string Describe(EvaluationResult r) => r switch
    {
        EvaluationResult.Allowed a => $"A:{a.Basis}:{a.Trace.CutNodeId}:{a.Trace.DecidingNodeId}:{a.Trace.DecidedBy}",
        EvaluationResult.Denied d => $"D:{d.Reason}:{d.Trace.CutNodeId}:{d.Trace.DecidingNodeId}:{d.Trace.DecidedBy}",
        _ => throw new InvalidOperationException(),
    };

    private static EvaluationResult.Allowed Allowed(EvaluationResult r) => Assert.IsType<EvaluationResult.Allowed>(r);

    private static EvaluationResult.Denied Denied(EvaluationResult r, AccessDenialReason reason)
    {
        var d = Assert.IsType<EvaluationResult.Denied>(r);
        Assert.Equal(reason, d.Reason);
        return d;
    }

    // ---- Gherkin scenarios

    [Fact]
    public void The_individual_ACE_overrides_the_group_ACE_in_the_same_Node()
    {
        var input = Input(NodeActions.Read, Node(1, aces: [UserAce(Pablo, NodeActions.Read), GroupAce(Family, NodeActions.None, NodeActions.Read)]));

        var allowed = Allowed(AccessEvaluator.Evaluate(input));

        Assert.Equal(AccessBasis.Acl, allowed.Basis);
        Assert.Equal(DecidedBy.Individual, allowed.Trace.DecidedBy);
        Assert.Equal(N(1), allowed.Trace.DecidingNodeId);
    }

    [Fact]
    public void Between_groups_deny_wins()
    {
        var input = Input(NodeActions.Read,
            Node(2),
            Node(1, aces: [GroupAce(Family, NodeActions.Read), GroupAce(Cousins, NodeActions.None, NodeActions.Read)]));

        var denied = Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.DeniedByAce);

        Assert.Equal(DecidedBy.Groups, denied.Trace.DecidedBy);
        Assert.Equal(N(1), denied.Trace.DecidingNodeId);
    }

    [Fact]
    public void The_closest_Node_decides_every_action()
    {
        var input = Input(NodeActions.Write,
            Node(3),
            Node(2, aces: [UserAce(Pablo, NodeActions.Read)]),
            Node(1, aces: [UserAce(Pablo, NodeActions.Read | NodeActions.Write)]));

        Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.NotGrantedByAce);
    }

    [Fact]
    public void The_no_inheritance_mark_stops_the_search_and_the_trace_names_the_cut()
    {
        var input = Input(NodeActions.Read,
            Node(2),
            Node(1, cut: true),
            Node(0, aces: [UserAce(Pablo, NodeActions.Read)]));

        var denied = Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.NoAce);

        Assert.Equal(N(1), denied.Trace.CutNodeId);
        Assert.Null(denied.Trace.DecidingNodeId);
    }

    [Fact]
    public void The_owner_is_immune_to_deny()
    {
        var input = Input(NodeActions.Delete, Node(1, aces: [UserAce(Owner, NodeActions.None, NodeActionCatalog.All)])) with { UserId = Owner };

        Assert.Equal(AccessBasis.Owner, Allowed(AccessEvaluator.Evaluate(input)).Basis);
    }

    [Fact]
    public void A_Token_is_denied_a_sensitive_action_even_for_the_owner()
    {
        var input = Input(NodeActions.Share, Node(1)) with
        {
            UserId = Owner,
            Principal = PrincipalKind.Token,
            TokenScopeActions = NodeActions.Read | NodeActions.Share,
            InTokenScope = true,
        };

        Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.SensitiveActionNotAllowed);
    }

    [Fact]
    public void The_superadmin_basis_only_applies_to_a_Pwa_Session()
    {
        var superadmin = Guid.Parse("00000000-0000-0000-0000-0000000000ee");
        var path = new[] { Node(1) };
        var baseInput = Input(NodeActions.Read, path) with
        {
            UserId = superadmin,
            Role = AccessRole.Superadmin,
            GroupIds = new HashSet<Guid>(),
        };

        var token = baseInput with { Principal = PrincipalKind.Token, TokenScopeActions = NodeActions.Read, InTokenScope = true };
        var oauth = baseInput with { Session = AccessSessionKind.OAuthClient, TokenScopeActions = NodeActions.Read, InTokenScope = true };
        var device = baseInput with { Session = AccessSessionKind.Device, InDeviceReach = true };

        Denied(AccessEvaluator.Evaluate(token), AccessDenialReason.NoAce);
        Denied(AccessEvaluator.Evaluate(oauth), AccessDenialReason.NoAce);
        Denied(AccessEvaluator.Evaluate(device), AccessDenialReason.NoAce);
        Assert.Equal(AccessBasis.Superadmin, Allowed(AccessEvaluator.Evaluate(baseInput)).Basis);
    }

    [Fact]
    public void A_Space_without_ACEs_is_private_by_default()
    {
        var path = new[] { Node(3), Node(2), Node(1) };

        foreach (var action in NodeActionCatalog.Singles)
        {
            Denied(AccessEvaluator.Evaluate(Input(action, path)), AccessDenialReason.NoAce);
        }
    }

    // ---- Table A: filters by kind of principal

    public static TheoryData<string, PrincipalKind, AccessSessionKind, NodeActions, NodeActions, bool, bool, AccessDenialReason?> TableA => new()
    {
        { "user, Pwa, any action", PrincipalKind.User, AccessSessionKind.Pwa, NodeActions.Share, NodeActions.None, false, false, null },
        { "user, OAuthClient, sensitive", PrincipalKind.User, AccessSessionKind.OAuthClient, NodeActions.Admin, NodeActions.None, false, false, AccessDenialReason.SensitiveActionNotAllowed },
        { "user, OAuthClient, action out of the grant", PrincipalKind.User, AccessSessionKind.OAuthClient, NodeActions.Write, NodeActions.Read, true, false, AccessDenialReason.OutOfClientGrant },
        { "user, OAuthClient, Node out of the grant", PrincipalKind.User, AccessSessionKind.OAuthClient, NodeActions.Read, NodeActions.Read, false, false, AccessDenialReason.OutOfClientGrant },
        { "user, OAuthClient, inside the grant", PrincipalKind.User, AccessSessionKind.OAuthClient, NodeActions.Read, NodeActions.Read, true, false, null },
        { "user, OAuthClient, without a grant", PrincipalKind.User, AccessSessionKind.OAuthClient, NodeActions.Read, NodeActions.None, false, false, AccessDenialReason.OutOfClientGrant },
        { "device, sensitive", PrincipalKind.User, AccessSessionKind.Device, NodeActions.TokenIssue, NodeActions.None, false, true, AccessDenialReason.SensitiveActionNotAllowed },
        { "device, outside reach", PrincipalKind.User, AccessSessionKind.Device, NodeActions.Read, NodeActions.None, false, false, AccessDenialReason.OutOfDeviceReach },
        { "device, inside reach", PrincipalKind.User, AccessSessionKind.Device, NodeActions.Read, NodeActions.None, false, true, null },
        { "token, sensitive", PrincipalKind.Token, AccessSessionKind.Pwa, NodeActions.Share, NodeActions.Share, true, false, AccessDenialReason.SensitiveActionNotAllowed },
        { "token, action out of scope", PrincipalKind.Token, AccessSessionKind.Pwa, NodeActions.Write, NodeActions.Read, true, false, AccessDenialReason.OutOfTokenScope },
        { "token, Node out of scope", PrincipalKind.Token, AccessSessionKind.Pwa, NodeActions.Read, NodeActions.Read, false, false, AccessDenialReason.OutOfTokenScope },
        { "token, inside", PrincipalKind.Token, AccessSessionKind.Pwa, NodeActions.Read, NodeActions.Read, true, false, null },
    };

    [Theory]
    [MemberData(nameof(TableA))]
    public void Table_A_filters_by_kind_of_principal(string row, PrincipalKind kind, AccessSessionKind session, NodeActions action, NodeActions scopeActions, bool inScope, bool inReach, AccessDenialReason? filter)
    {
        // The owner reaches «Evaluar» as Allowed(Owner): any other result is the filter.
        var input = Input(action, Node(1)) with
        {
            UserId = Owner,
            Principal = kind,
            Session = session,
            TokenScopeActions = scopeActions,
            InTokenScope = inScope,
            InDeviceReach = inReach,
        };

        var result = AccessEvaluator.Evaluate(input);

        if (filter is { } reason)
        {
            Denied(result, reason);
        }
        else
        {
            Assert.Equal(AccessBasis.Owner, Allowed(result).Basis);
        }

        Assert.NotNull(row);
    }

    // ---- Table B: user (steps 4 to 7)

    public static TheoryData<string, AccessRole, AccessSessionKind, PrincipalKind, bool, bool, bool, AccessBasis?> TableB => new()
    {
        { "superadmin Pwa, not owner, with deny", AccessRole.Superadmin, AccessSessionKind.Pwa, PrincipalKind.User, false, false, true, AccessBasis.Superadmin },
        { "superadmin OAuthClient, not owner", AccessRole.Superadmin, AccessSessionKind.OAuthClient, PrincipalKind.User, false, false, true, null },
        { "superadmin Device, not owner", AccessRole.Superadmin, AccessSessionKind.Device, PrincipalKind.User, false, false, true, null },
        { "superadmin Token, not owner", AccessRole.Superadmin, AccessSessionKind.Pwa, PrincipalKind.Token, false, false, true, null },
        { "superadmin, owner", AccessRole.Superadmin, AccessSessionKind.Pwa, PrincipalKind.User, true, false, true, AccessBasis.Owner },
        { "admin, owner, with deny", AccessRole.Admin, AccessSessionKind.Pwa, PrincipalKind.User, true, false, true, AccessBasis.Owner },
        { "user, owner, with deny", AccessRole.User, AccessSessionKind.Pwa, PrincipalKind.User, true, false, true, AccessBasis.Owner },
        { "admin, assigned, with deny", AccessRole.Admin, AccessSessionKind.Pwa, PrincipalKind.User, false, true, true, AccessBasis.AdminAssignment },
        { "admin, assigned, OAuthClient", AccessRole.Admin, AccessSessionKind.OAuthClient, PrincipalKind.User, false, true, true, null },
        { "admin, assigned, Device", AccessRole.Admin, AccessSessionKind.Device, PrincipalKind.User, false, true, true, null },
        { "admin, assigned, Token", AccessRole.Admin, AccessSessionKind.Pwa, PrincipalKind.Token, false, true, true, null },
        { "admin, not assigned", AccessRole.Admin, AccessSessionKind.Pwa, PrincipalKind.User, false, false, true, null },
        { "user, not owner", AccessRole.User, AccessSessionKind.Pwa, PrincipalKind.User, false, false, true, null },
        { "user with a stray assignment", AccessRole.User, AccessSessionKind.Pwa, PrincipalKind.User, false, true, true, null },
    };

    [Theory]
    [MemberData(nameof(TableB))]
    public void Table_B_resolves_the_user_roles(string row, AccessRole role, AccessSessionKind session, PrincipalKind kind, bool isOwner, bool assigned, bool hasDeny, AccessBasis? basis)
    {
        var userId = isOwner ? Owner : Pablo;
        var aces = hasDeny ? new[] { UserAce(userId, NodeActions.None, NodeActionCatalog.All) } : [];
        var input = Input(NodeActions.Read, Node(1, aces: aces)) with
        {
            UserId = userId,
            Role = role,
            Session = session,
            Principal = kind,
            TokenScopeActions = NodeActions.Read,
            InTokenScope = true,
            InDeviceReach = true,
            AssignedToSpace = assigned,
        };

        var result = AccessEvaluator.Evaluate(input);

        if (basis is { } expected)
        {
            Assert.Equal(expected, Allowed(result).Basis);
        }
        else
        {
            // Falls to the ACL, where the deny decides.
            Denied(result, AccessDenialReason.DeniedByAce);
        }

        Assert.NotNull(row);
    }

    [Fact]
    public void An_admin_assigned_to_the_owner_is_assigned_to_the_Space()
    {
        var input = Input(NodeActions.Delete, Node(1)) with { Role = AccessRole.Admin, AssignedToOwner = true };

        Assert.Equal(AccessBasis.AdminAssignment, Allowed(AccessEvaluator.Evaluate(input)).Basis);
    }

    // ---- Table C: ACL at the deciding Node, for the action Read

    public static TheoryData<string, NodeActions?, NodeActions?, NodeActions?, NodeActions?, AccessDenialReason?> TableC => new()
    {
        // individual allow, individual deny, group A allow, group A deny; the second group repeats the pattern in the same order below
        { "individual deny, group allow", null, NodeActions.Read, NodeActions.Read, null, AccessDenialReason.DeniedByAce },
        { "individual allow, group deny", NodeActions.Read, null, null, NodeActions.Read, null },
        { "individual exists without a, group allow", NodeActions.Write, null, NodeActions.Read, null, AccessDenialReason.NotGrantedByAce },
        { "no individual, one group deny and another allow", null, null, NodeActions.Read, NodeActions.Read, AccessDenialReason.DeniedByAce },
        { "no individual, group allow only", null, null, NodeActions.Read, null, null },
        { "no individual, groups without a", null, null, NodeActions.Write, null, AccessDenialReason.NotGrantedByAce },
    };

    [Theory]
    [MemberData(nameof(TableC))]
    public void Table_C_decides_in_the_deciding_Node(string row, NodeActions? indAllow, NodeActions? indDeny, NodeActions? groupAllow, NodeActions? groupDeny, AccessDenialReason? denial)
    {
        var aces = new List<Ace>();
        if (indAllow is not null || indDeny is not null)
        {
            aces.Add(UserAce(Pablo, indAllow ?? NodeActions.None, indDeny ?? NodeActions.None));
        }

        // "no individual, one group deny and another allow" needs two groups: the allow goes to Family and the deny to Cousins.
        if (groupAllow is not null)
        {
            aces.Add(GroupAce(Family, groupAllow.Value));
        }

        if (groupDeny is not null)
        {
            aces.Add(GroupAce(Cousins, NodeActions.None, groupDeny.Value));
        }

        var result = AccessEvaluator.Evaluate(Input(NodeActions.Read, Node(1, aces: aces.ToArray())));

        if (denial is { } reason)
        {
            Denied(result, reason);
        }
        else
        {
            Assert.Equal(AccessBasis.Acl, Allowed(result).Basis);
        }

        Assert.NotNull(row);
    }

    [Fact]
    public void Table_C_first_row_ACEs_of_other_principals_do_not_count()
    {
        var stranger = Guid.NewGuid();
        var otherGroup = Guid.NewGuid();
        var input = Input(NodeActions.Read, Node(1, aces: [UserAce(stranger, NodeActions.Read), GroupAce(otherGroup, NodeActions.Read)]));

        var denied = Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.NoAce);

        Assert.Null(denied.Trace.DecidingNodeId);
        Assert.Equal(DecidedBy.None, denied.Trace.DecidedBy);
    }

    // ---- Table D: inheritance

    [Fact]
    public void Table_D_row_1_the_ACE_of_the_ancestor_decides_by_inheritance()
    {
        var input = Input(NodeActions.Read, Node(3), Node(2), Node(1, aces: [UserAce(Pablo, NodeActions.Read)]));

        var allowed = Allowed(AccessEvaluator.Evaluate(input));

        Assert.Equal(N(1), allowed.Trace.DecidingNodeId);
    }

    [Fact]
    public void Table_D_row_2_the_closest_group_ACE_wins_over_a_farther_individual_one()
    {
        var input = Input(NodeActions.Read,
            Node(3),
            Node(2, aces: [GroupAce(Family, NodeActions.None, NodeActions.Read)]),
            Node(1, aces: [UserAce(Pablo, NodeActions.Read)]));

        Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.DeniedByAce);
    }

    [Fact]
    public void Table_D_row_3_a_child_ACE_that_does_not_mention_the_action_decides()
    {
        var input = Input(NodeActions.Read,
            Node(2, aces: [UserAce(Pablo, NodeActions.Write)]),
            Node(1, aces: [UserAce(Pablo, NodeActions.Read)]));

        Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.NotGrantedByAce);
    }

    [Fact]
    public void Table_D_row_4_the_mark_hides_an_ACE_only_in_the_ancestor()
    {
        var input = Input(NodeActions.Read, Node(3), Node(2, cut: true), Node(1, aces: [UserAce(Pablo, NodeActions.Read)]));

        Denied(AccessEvaluator.Evaluate(input), AccessDenialReason.NoAce);
    }

    [Fact]
    public void Table_D_row_5_the_ACE_of_the_marked_Node_decides()
    {
        var input = Input(NodeActions.Read,
            Node(3),
            Node(2, cut: true, aces: [UserAce(Pablo, NodeActions.Read)]),
            Node(1, aces: [UserAce(Pablo, NodeActions.None, NodeActions.Read)]));

        var allowed = Allowed(AccessEvaluator.Evaluate(input));

        Assert.Equal(N(2), allowed.Trace.DecidingNodeId);
        Assert.Equal(N(2), allowed.Trace.CutNodeId);
    }

    [Theory]
    [InlineData(AccessRole.User, true, false)]
    [InlineData(AccessRole.Superadmin, false, false)]
    [InlineData(AccessRole.Admin, false, true)]
    public void Table_D_row_6_the_mark_only_affects_the_ACL(AccessRole role, bool isOwner, bool assigned)
    {
        var input = Input(NodeActions.Delete, Node(2, cut: true), Node(1)) with
        {
            UserId = isOwner ? Owner : Pablo,
            Role = role,
            AssignedToSpace = assigned,
        };

        Assert.IsType<EvaluationResult.Allowed>(AccessEvaluator.Evaluate(input));
    }

    [Fact]
    public void EvaluateAll_matches_Evaluate_for_every_action_of_the_catalogue()
    {
        var path = new[] { Node(2), Node(1, aces: [UserAce(Pablo, NodeActions.Read | NodeActions.Write, NodeActions.Delete), GroupAce(Family, NodeActions.Move)]) };
        var input = Input(NodeActions.Read, path);

        var all = AccessEvaluator.EvaluateAll(input);

        Assert.Equal(NodeActionCatalog.Singles.Count, all.Count);
        foreach (var action in NodeActionCatalog.Singles)
        {
            Assert.Equal(Describe(AccessEvaluator.Evaluate(input with { Action = action })), Describe(all[action]));
        }
    }
}

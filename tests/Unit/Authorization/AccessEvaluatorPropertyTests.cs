using CsCheck;
using DeviceCloud.Authorization.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>
/// Issue 0075, domain layer (ADR-0017): properties of the evaluator over random trees (up to 20 levels, 1 to 5 groups, random ACEs and marks) against a naive
/// oracle that is a literal reading of ADR-0007 and lives only here. Cases: <c>DC_PROPERTY_CASES</c>; a failure prints the CsCheck seed (replay with
/// <c>DC_PROPERTY_SEED</c>).
/// </summary>
[Trait("Category", "Property")]
public class AccessEvaluatorPropertyTests
{
    private static readonly Guid OwnerId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid UserId = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid StrangerId = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly Guid[] Groups = Enumerable.Range(1, 5).Select(i => new Guid(i, 0, 0, 0, 0, 0, 0, 0, 0, 0, 7)).ToArray();

    private static int Cases() =>
        int.TryParse(Environment.GetEnvironmentVariable("DC_PROPERTY_CASES"), out var n) && n > 0 ? n : 300;

    private static string? Seed => Environment.GetEnvironmentVariable("DC_PROPERTY_SEED") is { Length: > 0 } s ? s : null;

    // ---- generators

    /// <summary>A principal index: 0 is the user, 1 to 5 their groups (when a member), 6 a stranger.</summary>
    private sealed record AceSpec(int Principal, int AllowMask, int DenyMask);

    private sealed record NodeSpec(bool Cut, List<AceSpec> Aces);

    private sealed record Spec(
        bool IsToken, int Session, int Role, bool IsOwner,
        bool AssignedToSpace, bool AssignedToOwner, int ActionIndex, int GroupMask,
        int ScopeMask, bool InScope, bool InReach,
        List<NodeSpec> Path);

    private static readonly Gen<AceSpec> AceGen =
        Gen.Select(Gen.Int[0, 6], Gen.Int[0, 1023], Gen.Int[0, 1023]).Select((p, a, d) =>
        {
            var deny = d & ~a;
            return a == 0 && deny == 0 ? new AceSpec(p, 1, 0) : new AceSpec(p, a, deny);
        });

    private static readonly Gen<NodeSpec> NodeGen =
        Gen.Select(Gen.Int[0, 5], AceGen.List[0, 4]).Select((c, aces) => new NodeSpec(c == 0, aces));

    private static readonly Gen<Spec> SpecGen =
        Gen.Select(
            Gen.Select(Gen.Bool, Gen.Int[0, 2], Gen.Int[0, 2], Gen.Bool),
            Gen.Select(Gen.Bool, Gen.Bool, Gen.Int[0, 9], Gen.Int[0, 31]),
            Gen.Select(Gen.Int[0, 1023], Gen.Bool, Gen.Bool),
            NodeGen.List[1, 20])
        .Select((a, b, c, path) => new Spec(a.Item1, a.Item2, a.Item3, a.Item4, b.Item1, b.Item2, b.Item3, b.Item4, c.Item1, c.Item2, c.Item3, path));

    private static AcePrincipal PrincipalOf(int index) => index switch
    {
        0 => AcePrincipal.User(UserId),
        6 => AcePrincipal.User(StrangerId),
        _ => AcePrincipal.Group(Groups[index - 1]),
    };

    private static Ace ToAce(AceSpec s) => Ace.Create(PrincipalOf(s.Principal), (NodeActions)s.AllowMask, (NodeActions)s.DenyMask);

    /// <summary>One ACE per principal in a Node: the first wins.</summary>
    private static List<AceSpec> Distinct(List<AceSpec> aces) => aces.GroupBy(a => a.Principal).Select(g => g.First()).ToList();

    private static EvaluationInput ToInput(Spec s)
    {
        var path = new List<PathNode>();
        for (var i = 0; i < s.Path.Count; i++)
        {
            path.Add(new PathNode(new Guid(i + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3), s.Path[i].Cut, Distinct(s.Path[i].Aces).Select(ToAce).ToArray()));
        }

        var groups = new HashSet<Guid>();
        for (var g = 0; g < 5; g++)
        {
            if ((s.GroupMask & (1 << g)) != 0)
            {
                groups.Add(Groups[g]);
            }
        }

        return new EvaluationInput
        {
            Principal = s.IsToken ? PrincipalKind.Token : PrincipalKind.User,
            Session = (AccessSessionKind)s.Session,
            UserId = s.IsOwner ? OwnerId : UserId,
            Role = (AccessRole)s.Role,
            Action = NodeActionCatalog.Singles[s.ActionIndex],
            TokenScopeActions = (NodeActions)s.ScopeMask,
            InTokenScope = s.InScope,
            InDeviceReach = s.InReach,
            OwnerUserId = OwnerId,
            AssignedToSpace = s.AssignedToSpace,
            AssignedToOwner = s.AssignedToOwner,
            GroupIds = groups,
            Path = path,
        };
    }

    private static string Describe(EvaluationResult r) => r switch
    {
        EvaluationResult.Allowed a => $"A:{a.Basis}",
        EvaluationResult.Denied d => $"D:{d.Reason}",
        _ => throw new InvalidOperationException(),
    };

    private static bool IsAllowed(EvaluationResult r) => r is EvaluationResult.Allowed;

    private static void Check(Func<Spec, bool> property) =>
        SpecGen.Sample(property, iter: Cases(), seed: Seed, threads: 1, print: s => $"{s}");

    // ---- the oracle: a literal reading of ADR-0007, climbing Node by Node

    private static string Oracle(EvaluationInput i)
    {
        var action = i.Action;
        var isPwaUser = i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.Pwa;
        var sensitive = (action & NodeActionCatalog.SensitiveActions) != 0;

        if (sensitive && (i.Principal == PrincipalKind.Token || i.Session != AccessSessionKind.Pwa))
        {
            return "D:SensitiveActionNotAllowed";
        }

        if (i.Principal == PrincipalKind.Token && ((i.TokenScopeActions & action) == 0 || !i.InTokenScope))
        {
            return "D:OutOfTokenScope";
        }

        if (i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.OAuthClient && ((i.TokenScopeActions & action) == 0 || !i.InTokenScope))
        {
            return "D:OutOfClientGrant";
        }

        if (i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.Device && !i.InDeviceReach)
        {
            return "D:OutOfDeviceReach";
        }

        if (isPwaUser && i.Role == AccessRole.Superadmin)
        {
            return i.UserId == i.OwnerUserId ? "A:Owner" : "A:Superadmin";
        }

        if (i.UserId == i.OwnerUserId)
        {
            return "A:Owner";
        }

        if (isPwaUser && i.Role == AccessRole.Admin && (i.AssignedToSpace || i.AssignedToOwner))
        {
            return "A:AdminAssignment";
        }

        // ACL: climb from the Node; stop at the first Node that has an ACE of the user or of their groups, or after the first mark.
        for (var depth = 0; depth < i.Path.Count; depth++)
        {
            var node = i.Path[depth];
            var mine = node.Aces.Where(a => a.Principal == AcePrincipal.User(i.UserId)).ToList();
            var theirs = node.Aces.Where(a => a.Principal.Type == AcePrincipalType.Group && i.GroupIds.Contains(a.Principal.Id)).ToList();

            if (mine.Count > 0)
            {
                var ace = mine[0];
                return (ace.Deny & action) != 0 ? "D:DeniedByAce" : (ace.Allow & action) != 0 ? "A:Acl" : "D:NotGrantedByAce";
            }

            if (theirs.Count > 0)
            {
                var anyDeny = theirs.Any(a => (a.Deny & action) != 0);
                var anyAllow = theirs.Any(a => (a.Allow & action) != 0);
                return anyDeny ? "D:DeniedByAce" : anyAllow ? "A:Acl" : "D:NotGrantedByAce";
            }

            if (node.InheritanceCut)
            {
                break;
            }
        }

        return "D:NoAce";
    }

    // ---- properties

    [Fact]
    public void The_evaluator_matches_the_oracle() =>
        Check(s =>
        {
            var input = ToInput(s);
            return Describe(AccessEvaluator.Evaluate(input)) == Oracle(input);
        });

    [Fact]
    public void EvaluateAll_matches_the_oracle_for_every_action() =>
        Check(s =>
        {
            var input = ToInput(s);
            var all = AccessEvaluator.EvaluateAll(input);
            return NodeActionCatalog.Singles.All(a => Describe(all[a]) == Oracle(input with { Action = a }));
        });

    [Fact]
    public void An_OAuth_client_with_a_grant_decides_as_a_Token_with_the_same_scope() =>
        Check(spec =>
        {
            var token = ToInput(spec) with { Principal = PrincipalKind.Token, Session = AccessSessionKind.OAuthClient };
            var client = token with { Principal = PrincipalKind.User };
            var expected = Describe(AccessEvaluator.Evaluate(token)).Replace("D:OutOfTokenScope", "D:OutOfClientGrant");
            return Describe(AccessEvaluator.Evaluate(client)) == expected;
        });

    [Fact]
    public void The_owner_always_has_everything() =>
        Check(s =>
        {
            var input = ToInput(s with { IsOwner = true, IsToken = false, Session = (int)AccessSessionKind.Pwa });
            return NodeActionCatalog.Singles.All(a => IsAllowed(AccessEvaluator.Evaluate(input with { Action = a })));
        });

    [Fact]
    public void Adding_deny_flags_to_an_existing_ACE_never_grants() =>
        Check(s =>
        {
            var input = ToInput(s);
            var before = AccessEvaluator.Evaluate(input);
            if (IsAllowed(before))
            {
                return true;
            }

            // Every existing ACE gains «deny everything it did not deny yet»: whatever was refused stays refused.
            var path = input.Path.Select(n => n with
            {
                Aces = n.Aces.Select(a => Ace.Create(a.Principal, NodeActions.None, NodeActionCatalog.All)).ToArray(),
            }).ToList();
            return !IsAllowed(AccessEvaluator.Evaluate(input with { Path = path }));
        });

    [Fact]
    public void Adding_one_deny_flag_to_one_ACE_never_grants() =>
        Check(s =>
        {
            var input = ToInput(s);
            var before = AccessEvaluator.Evaluate(input);
            if (IsAllowed(before))
            {
                return true;
            }

            foreach (var flag in NodeActionCatalog.Singles)
            {
                for (var n = 0; n < input.Path.Count; n++)
                {
                    for (var k = 0; k < input.Path[n].Aces.Count; k++)
                    {
                        var ace = input.Path[n].Aces[k];
                        var changed = Ace.Create(ace.Principal, ace.Allow & ~flag, ace.Deny | flag);
                        var aces = input.Path[n].Aces.ToArray();
                        aces[k] = changed;
                        var path = input.Path.ToList();
                        path[n] = path[n] with { Aces = aces };
                        if (IsAllowed(AccessEvaluator.Evaluate(input with { Path = path })))
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        });

    [Fact]
    public void Adding_an_ACE_without_allow_never_grants() =>
        Check(s =>
        {
            var input = ToInput(s);
            if (IsAllowed(AccessEvaluator.Evaluate(input)))
            {
                return true;
            }

            for (var n = 0; n < input.Path.Count; n++)
            {
                foreach (var principal in new[] { AcePrincipal.User(input.UserId) }.Concat(input.GroupIds.Select(AcePrincipal.Group)))
                {
                    if (input.Path[n].Aces.Any(a => a.Principal == principal))
                    {
                        continue;
                    }

                    var aces = input.Path[n].Aces.Append(Ace.Create(principal, NodeActions.None, NodeActions.Read)).ToArray();
                    var path = input.Path.ToList();
                    path[n] = path[n] with { Aces = aces };
                    if (IsAllowed(AccessEvaluator.Evaluate(input with { Path = path })))
                    {
                        return false;
                    }
                }
            }

            return true;
        });

    [Fact]
    public void Cutting_the_inheritance_never_grants() =>
        Check(s =>
        {
            var input = ToInput(s);
            if (IsAllowed(AccessEvaluator.Evaluate(input)))
            {
                return true;
            }

            for (var n = 0; n < input.Path.Count; n++)
            {
                var path = input.Path.ToList();
                path[n] = path[n] with { InheritanceCut = true };
                if (IsAllowed(AccessEvaluator.Evaluate(input with { Path = path })))
                {
                    return false;
                }
            }

            return true;
        });

    [Fact]
    public void A_Token_is_a_subset_of_the_user_and_of_its_scope() =>
        Check(s =>
        {
            var token = ToInput(s with { IsToken = true });
            if (!IsAllowed(AccessEvaluator.Evaluate(token)))
            {
                return true;
            }

            var asUser = token with { Principal = PrincipalKind.User, Session = AccessSessionKind.Pwa };
            return IsAllowed(AccessEvaluator.Evaluate(asUser)) && token.InTokenScope && (token.TokenScopeActions & token.Action) != 0;
        });

    [Fact]
    public void A_Device_is_a_subset_of_the_user() =>
        Check(s =>
        {
            var device = ToInput(s with { IsToken = false, Session = (int)AccessSessionKind.Device });
            if (!IsAllowed(AccessEvaluator.Evaluate(device)))
            {
                return true;
            }

            var asUser = device with { Session = AccessSessionKind.Pwa };
            return IsAllowed(AccessEvaluator.Evaluate(asUser)) && device.InDeviceReach;
        });

    [Fact]
    public void Sensitive_actions_are_never_granted_to_a_Token_an_OAuthClient_or_a_Device() =>
        Check(s =>
        {
            var input = ToInput(s);
            if (!NodeActionCatalog.IsSensitive(input.Action))
            {
                return true;
            }

            var restricted = input.Principal == PrincipalKind.Token || input.Session != AccessSessionKind.Pwa;
            return !restricted || !IsAllowed(AccessEvaluator.Evaluate(input));
        });

    [Fact]
    public void Only_a_user_in_a_Pwa_Session_gets_the_AdminAssignment_or_Superadmin_basis() =>
        Check(s =>
        {
            var input = ToInput(s);
            var result = AccessEvaluator.Evaluate(input);
            var pwaUser = input.Principal == PrincipalKind.User && input.Session == AccessSessionKind.Pwa;
            return pwaUser || result is not EvaluationResult.Allowed { Basis: AccessBasis.AdminAssignment or AccessBasis.Superadmin };
        });

    [Fact]
    public void The_result_does_not_depend_on_the_order_of_the_ACEs() =>
        Check(s =>
        {
            var input = ToInput(s);
            var reversed = input with { Path = input.Path.Select(n => n with { Aces = n.Aces.Reverse().ToArray() }).ToList() };
            return Describe(AccessEvaluator.Evaluate(input)) == Describe(AccessEvaluator.Evaluate(reversed));
        });

    [Fact]
    public void Leaving_a_group_can_grant_access_which_documents_that_it_is_not_a_property()
    {
        // authorization.md 5.3: a group ACE with deny in a close Node decides; once the user leaves, a farther ACE decides.
        var family = Groups[0];
        var input = new EvaluationInput
        {
            Action = NodeActions.Read,
            UserId = UserId,
            OwnerUserId = OwnerId,
            GroupIds = new HashSet<Guid> { family },
            Path =
            [
                new PathNode(Guid.NewGuid(), false, [Ace.Create(AcePrincipal.Group(family), NodeActions.None, NodeActions.Read)]),
                new PathNode(Guid.NewGuid(), false, [Ace.Create(AcePrincipal.User(UserId), NodeActions.Read, NodeActions.None)]),
            ],
        };

        Assert.False(IsAllowed(AccessEvaluator.Evaluate(input)));
        Assert.True(IsAllowed(AccessEvaluator.Evaluate(input with { GroupIds = new HashSet<Guid>() })));
    }
}

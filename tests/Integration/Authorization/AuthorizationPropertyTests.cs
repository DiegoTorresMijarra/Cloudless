using CsCheck;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using AcePrincipal = DeviceCloud.Authorization.Domain.AcePrincipal;
using AdminTargetType = DeviceCloud.Authorization.Domain.AdminTargetType;
using DomainActions = DeviceCloud.Authorization.Domain.NodeActions;
using IdentityDomain = DeviceCloud.Identity.Domain;
using StorageDomain = DeviceCloud.Storage.Domain;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0092, integration layer (ADR-0017): <see cref="IAuthorizationService"/> over real PostgreSQL, Identity and Storage against the oracle of issue
/// 0075 for random worlds: Storage trees up to 128 levels deep, groups, ACEs, inheritance marks, admin assignments (over the Space and over the owner,
/// Q53), DeviceRoots, and principals of every kind (users of the PWA, OAuth clients, Devices and Tokens, of users, admins and superadmins).
/// Cases: <c>DC_PROPERTY_CASES</c> (200 by default, 50 queries each); a failure prints the CsCheck seed (replay with <c>DC_PROPERTY_SEED</c>) and the
/// shrunk scenario. The oracle is a copy of <c>AccessEvaluatorPropertyTests.Oracle</c> (the Unit project is another assembly): a literal reading of
/// ADR-0007 that does not share code with the evaluator.
/// </summary>
[Trait("Category", "Property")]
public sealed class AuthorizationPropertyTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const int UserCount = 6; // 0 owner, 1 and 2 users, 3 and 4 admins, 5 superadmin
    private const int GroupCount = 3;
    private const int MaxExtraNodes = 15;

    private static int Cases() =>
        int.TryParse(Environment.GetEnvironmentVariable("DC_PROPERTY_CASES"), out var n) && n > 0 ? n : 200;

    private static string? Seed => Environment.GetEnvironmentVariable("DC_PROPERTY_SEED") is { Length: > 0 } s ? s : null;

    // ---- the scenario (a plain value: CsCheck shrinks it)

    /// <summary>Principal 0 to 5 are the users, 6 to 8 the groups.</summary>
    private sealed record AceSpec(int Principal, int Allow, int Deny);

    /// <summary>Kind: 0 user of the PWA, 1 OAuth client, 2 Device, 3 Token. Device: 0 and 1 have a DeviceRoot (if the scenario made one), 2 is unknown.</summary>
    private sealed record QuerySpec(int User, int Kind, int Node, int Action, List<int> ScopeNodes, int ScopeMask, int Device);

    private sealed record Scenario(
        int OwnerRole, int Depth, List<int> Extra, List<(int Node, AceSpec Ace)> Aces, List<int> Cuts, List<(int Node, int Device)> Devices,
        List<int> GroupMasks, List<bool> Assign, List<QuerySpec> Queries)
    {
        public override string ToString() =>
            $"Scenario(OwnerRole={OwnerRole}, Depth={Depth}, Extra=[{string.Join(",", Extra)}], Aces=[{string.Join(",", Aces.Select(a => $"{a.Node}:{a.Ace}"))}], " +
            $"Cuts=[{string.Join(",", Cuts)}], Devices=[{string.Join(",", Devices)}], GroupMasks=[{string.Join(",", GroupMasks)}], Assign=[{string.Join(",", Assign)}], " +
            $"Queries=[{string.Join(" | ", Queries.Select(q => q.ToString()))}])";
    }

    private static readonly Gen<AceSpec> AceGen =
        Gen.Select(Gen.Int[0, UserCount + GroupCount - 1], Gen.Int[0, 1023], Gen.Int[0, 1023]).Select((p, a, d) =>
        {
            var deny = d & ~a;
            return a == 0 && deny == 0 ? new AceSpec(p, 1, 0) : new AceSpec(p, a, deny);
        });

    private static readonly Gen<QuerySpec> QueryGen =
        Gen.Select(Gen.Int[0, UserCount - 1], Gen.Int[0, 3], Gen.Int[0, 100_000], Gen.Int[0, 9], Gen.Int[0, 100_000].List[1, 3], Gen.Int[0, 1023], Gen.Int[0, 2])
            .Select((u, k, n, a, s, m, d) => new QuerySpec(u, k, n, a, s, m, d));

    private static readonly Gen<int> DepthGen =
        Gen.Select(Gen.Int[0, 2], Gen.Int[0, 6], Gen.Int[7, 99], Gen.Int[100, 127]).Select((c, small, medium, big) => c == 0 ? small : c == 1 ? medium : big);

    private static readonly Gen<Scenario> ScenarioGen =
        Gen.Select(
            Gen.Select(Gen.Int[0, 2], DepthGen, Gen.Int[0, 100_000].List[0, MaxExtraNodes]),
            Gen.Select(Gen.Int[0, 100_000], AceGen).List[0, 40],
            Gen.Int[0, 100_000].List[0, 6],
            Gen.Select(Gen.Int[0, 100_000], Gen.Int[0, 1]).List[0, 3],
            Gen.Int[0, (1 << UserCount) - 1].List[GroupCount],
            Gen.Bool.List[4],
            QueryGen.List[50])
        .Select((a, aces, cuts, devices, masks, assign, queries) => new Scenario(a.Item1, a.Item2, a.Item3, aces, cuts, devices, masks, assign, queries));

    // ---- the model of a scenario: the tree and its facts, as the oracle needs them

    private sealed class Model
    {
        public Guid[] Users = [];
        public AccessRole[] Roles = [];
        public Guid[] Groups = [];
        public HashSet<Guid>[] Members = [];
        public Guid SpaceId;
        public List<Guid> Ids = [];
        public List<int> Parent = []; // -1 for the root
        public List<bool> Cut = [];
        public List<Dictionary<int, AceSpec>> Aces = [];
        public List<int> DeviceOf = []; // -1, 0 or 1
        public Guid[] DeviceIds = [Guid.NewGuid(), Guid.NewGuid()];
        public bool[] Assign = [];
        public int Count => Ids.Count;

        public bool IsAncestor(int ancestor, int node)
        {
            for (var n = Parent[node]; n >= 0; n = Parent[n])
                if (n == ancestor) return true;
            return false;
        }

        public int DepthOf(int node)
        {
            var d = 0;
            for (var n = node; Parent[n] >= 0; n = Parent[n]) d++;
            return d;
        }

        public bool InSubtree(int node, int root) => node == root || IsAncestor(root, node);
    }

    private static Model Build(Scenario s)
    {
        var m = new Model
        {
            Users = Enumerable.Range(0, UserCount).Select(_ => Guid.NewGuid()).ToArray(),
            Roles = [(AccessRole)s.OwnerRole, AccessRole.User, AccessRole.User, AccessRole.Admin, AccessRole.Admin, AccessRole.Superadmin],
            Groups = Enumerable.Range(0, GroupCount).Select(_ => Guid.NewGuid()).ToArray(),
            SpaceId = Guid.NewGuid(),
            Assign = [.. s.Assign],
        };
        m.Members = Enumerable.Range(0, GroupCount)
            .Select(g => Enumerable.Range(0, UserCount).Where(u => (s.GroupMasks[g] & (1 << u)) != 0).Select(u => m.Users[u]).ToHashSet()).ToArray();

        void AddNode(int parent)
        {
            m.Ids.Add(Guid.NewGuid());
            m.Parent.Add(parent);
            m.Cut.Add(false);
            m.Aces.Add([]);
            m.DeviceOf.Add(-1);
        }

        AddNode(-1);
        for (var i = 1; i <= s.Depth; i++)
            AddNode(i - 1);
        foreach (var raw in s.Extra)
        {
            var parent = raw % m.Count;
            AddNode(m.DepthOf(parent) >= 127 ? 0 : parent);
        }

        foreach (var (rawNode, ace) in s.Aces)
            m.Aces[rawNode % m.Count].TryAdd(ace.Principal, ace); // one ACE per principal in a Node: the first wins

        if (m.Count > 1)
        {
            foreach (var raw in s.Cuts)
                m.Cut[1 + raw % (m.Count - 1)] = true;

            foreach (var (raw, device) in s.Devices)
            {
                var node = 1 + raw % (m.Count - 1);
                var nested = Enumerable.Range(0, m.Count).Any(o => m.DeviceOf[o] >= 0 && (m.IsAncestor(o, node) || m.IsAncestor(node, o) || o == node));
                if (!nested && !m.DeviceOf.Contains(device))
                    m.DeviceOf[node] = device;
            }
        }

        return m;
    }

    private static AcePrincipal AcePrincipalOf(Model m, int index) =>
        index < UserCount ? AcePrincipal.User(m.Users[index]) : AcePrincipal.Group(m.Groups[index - UserCount]);

    private static Ace ToAce(Model m, AceSpec s) => Ace.Create(AcePrincipalOf(m, s.Principal), (DomainActions)s.Allow, (DomainActions)s.Deny);

    // ---- the real world

    private sealed class Rig(OidcTestHost host, string connectionString) : IAsyncDisposable
    {
        public OidcTestHost Host { get; } = host;
        public string ConnectionString { get; } = connectionString;

        public ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
            return Host.DisposeAsync();
        }
    }

    private async Task<Rig> StartAsync(Action<IServiceCollection>? configureServices = null)
    {
        var database = $"authzprop_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: configureServices);
        return new Rig(host, connectionString);
    }

    /// <summary>Writes the scenario into the real stores through their repositories (never through SQL).</summary>
    private static async Task SeedAsync(IServiceProvider services, Model m)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var now = DateTimeOffset.UtcNow;
        var ct = CancellationToken.None;

        var users = sp.GetRequiredService<IUserRepository>();
        for (var i = 0; i < UserCount; i++)
        {
            var role = m.Roles[i] switch { AccessRole.Admin => IdentityDomain.GlobalRole.Admin, AccessRole.Superadmin => IdentityDomain.GlobalRole.Superadmin, _ => IdentityDomain.GlobalRole.User };
            await users.AddAsync(IdentityDomain.User.Create(new IdentityDomain.UserId(m.Users[i]), IdentityDomain.UserName.Create("u" + m.Users[i].ToString("N")[..24]),
                "user " + i, role, null, now), ct);
        }

        var (space, root) = StorageDomain.Space.Create(new StorageDomain.SpaceId(m.SpaceId), new StorageDomain.NodeId(m.Ids[0]),
            StorageDomain.NodeName.Create("p-" + m.SpaceId.ToString("N")), StorageDomain.SpaceKind.Shared, new StorageDomain.UserId(m.Users[0]), null, null, 30, now);
        await sp.GetRequiredService<ISpaceRepository>().AddAsync(space, root, ct);

        var nodes = sp.GetRequiredService<INodeRepository>();
        var unit = sp.GetRequiredService<IStorageUnitOfWork>();
        for (var i = 1; i < m.Count; i++)
        {
            var index = i;
            await unit.ExecuteAsync(async token =>
            {
                var parent = await nodes.LockParentForInsertAsync(new StorageDomain.NodeId(m.Ids[m.Parent[index]]), token) ?? throw new InvalidOperationException("no parent");
                var ancestors = (await nodes.GetAncestorsAsync(parent.Id, token)).Skip(1).Select(a => a.Node).ToList();
                var device = m.DeviceOf[index];
                var child = StorageDomain.Node.CreateChild(new StorageDomain.NodeId(m.Ids[index]),
                    device >= 0 ? StorageDomain.NodeKind.DeviceRoot : StorageDomain.NodeKind.Folder, StorageDomain.NodeName.Create("n" + index), parent, ancestors, 128,
                    device >= 0 ? new StorageDomain.DeviceId(m.DeviceIds[device]) : null, now);
                await nodes.AddAsync(child, token);
                return child;
            }, ct);
        }

        var groups = sp.GetRequiredService<IGroupRepository>();
        var author = m.Users[5];
        for (var g = 0; g < GroupCount; g++)
        {
            await groups.AddAsync(UserGroup.Create(m.Groups[g], "g-" + m.Groups[g].ToString("N"), null, author, now), ct);
            foreach (var member in m.Members[g])
                await groups.AddMemberAsync(m.Groups[g], member, author, now, ct);
        }

        var acls = sp.GetRequiredService<INodeAclRepository>();
        var authorization = sp.GetRequiredService<IAuthorizationUnitOfWork>();
        for (var i = 0; i < m.Count; i++)
        {
            if (m.Aces[i].Count == 0 && !m.Cut[i])
                continue;
            var acl = new NodeAcl(m.Ids[i], m.SpaceId);
            foreach (var ace in m.Aces[i].Values)
                acl.PutAce(ToAce(m, ace), 256);
            if (m.Cut[i])
                acl.SetInheritanceCut(AclNodeKind.Folder, i == 0);
            acl.Stamp(author, now);
            await authorization.ExecuteAsync(async token =>
            {
                await acls.SaveAsync(acl, token);
                return 0;
            }, ct);
        }

        var assignments = sp.GetRequiredService<IAdminAssignmentRepository>();
        for (var a = 0; a < 2; a++)
        {
            var admin = m.Users[3 + a];
            if (m.Assign[2 * a])
                await assignments.AddAsync(AdminAssignment.Create(admin, AccessRole.Admin, AdminTargetType.Space, m.SpaceId, null, AdminAssignmentOrigin.Manual, now, admin), ct);
            if (m.Assign[2 * a + 1])
                await assignments.AddAsync(AdminAssignment.Create(admin, AccessRole.Admin, AdminTargetType.User, m.Users[0], AccessRole.User, AdminAssignmentOrigin.Manual, now, admin), ct);
        }
    }

    // ---- principals and the evaluation input of a query

    private static CurrentPrincipal PrincipalOf(Model m, QuerySpec q, out Guid[] scopeNodes)
    {
        var user = m.Users[q.User];
        var role = m.Roles[q.User] switch { AccessRole.Admin => GlobalRole.Admin, AccessRole.Superadmin => GlobalRole.Superadmin, _ => GlobalRole.User };
        scopeNodes = [];
        switch (q.Kind)
        {
            case 0:
                return new CurrentPrincipal(PrincipalType.User, user, user, role, null, Guid.NewGuid(), SessionKind.Pwa);
            case 1:
                scopeNodes = q.ScopeNodes.Select(n => m.Ids[n % m.Count]).Distinct().ToArray();
                return new CurrentPrincipal(PrincipalType.User, user, user, role,
                    new TokenScope(scopeNodes, DomainActionsNames((DomainActions)q.ScopeMask)), Guid.NewGuid(), SessionKind.OAuthClient);
            case 2:
                var device = q.Device < 2 ? m.DeviceIds[q.Device] : Guid.NewGuid();
                return new CurrentPrincipal(PrincipalType.Device, device, user, role, null, Guid.NewGuid(), SessionKind.Device);
            default:
                scopeNodes = q.ScopeNodes.Select(n => m.Ids[n % m.Count]).Distinct().ToArray();
                return new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), user, role,
                    new TokenScope(scopeNodes, DomainActionsNames((DomainActions)q.ScopeMask)), null, null);
        }
    }

    private static string[] DomainActionsNames(DomainActions mask) => [.. NodeActionCatalog.NamesOf(mask)];

    private static EvaluationInput InputOf(Model m, QuerySpec q, DomainActions action)
    {
        var node = q.Node % m.Count;
        var path = new List<PathNode>();
        for (var n = node; n >= 0; n = m.Parent[n])
            path.Add(new PathNode(m.Ids[n], m.Cut[n], m.Aces[n].Values.Select(a => ToAce(m, a)).ToArray()));

        var isToken = q.Kind == 3;
        var isScoped = isToken || q.Kind == 1;
        var scope = (DomainActions)q.ScopeMask;
        var scopeIndexes = q.ScopeNodes.Select(n => n % m.Count).Distinct().ToList();
        var deviceRoots = Enumerable.Range(0, m.Count).Where(n => q.Device < 2 && m.DeviceOf[n] == q.Device).ToList();
        var ownerIsUser = m.Roles[0] == AccessRole.User;
        var adminIndex = q.User - 3;
        return new EvaluationInput
        {
            Principal = isToken ? PrincipalKind.Token : PrincipalKind.User,
            Session = q.Kind == 1 ? AccessSessionKind.OAuthClient : q.Kind == 2 ? AccessSessionKind.Device : AccessSessionKind.Pwa,
            UserId = m.Users[q.User],
            Role = m.Roles[q.User],
            Action = action,
            TokenScopeActions = isScoped ? scope : DomainActions.None,
            InTokenScope = isScoped && scopeIndexes.Any(r => m.InSubtree(node, r)),
            InDeviceReach = q.Kind == 2 && deviceRoots.Any(r => m.InSubtree(node, r)),
            OwnerUserId = m.Users[0],
            AssignedToSpace = adminIndex is 0 or 1 && m.Assign[2 * adminIndex],
            AssignedToOwner = adminIndex is 0 or 1 && m.Assign[2 * adminIndex + 1] && ownerIsUser,
            GroupIds = Enumerable.Range(0, GroupCount).Where(g => m.Members[g].Contains(m.Users[q.User])).Select(g => m.Groups[g]).ToHashSet(),
            Path = path,
        };
    }

    // ---- the oracle: a copy of AccessEvaluatorPropertyTests.Oracle (ADR-0007, climbing Node by Node)

    private static string Oracle(EvaluationInput i)
    {
        var action = i.Action;
        var isPwaUser = i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.Pwa;
        var sensitive = (action & NodeActionCatalog.SensitiveActions) != 0;

        if (sensitive && (i.Principal == PrincipalKind.Token || i.Session != AccessSessionKind.Pwa))
            return "D:SensitiveActionNotAllowed";

        if (i.Principal == PrincipalKind.Token && ((i.TokenScopeActions & action) == 0 || !i.InTokenScope))
            return "D:OutOfTokenScope";

        if (i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.OAuthClient && ((i.TokenScopeActions & action) == 0 || !i.InTokenScope))
            return "D:OutOfClientGrant";

        if (i.Principal == PrincipalKind.User && i.Session == AccessSessionKind.Device && !i.InDeviceReach)
            return "D:OutOfDeviceReach";

        if (isPwaUser && i.Role == AccessRole.Superadmin)
            return i.UserId == i.OwnerUserId ? "A:Owner" : "A:Superadmin";

        if (i.UserId == i.OwnerUserId)
            return "A:Owner";

        if (isPwaUser && i.Role == AccessRole.Admin && (i.AssignedToSpace || i.AssignedToOwner))
            return "A:AdminAssignment";

        foreach (var node in i.Path)
        {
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
                break;
        }

        return "D:NoAce";
    }

    private static string Describe(AuthorizationDecision d) => d switch
    {
        AuthorizationDecision.Allowed a => $"A:{a.Basis}",
        AuthorizationDecision.Denied x => $"D:{x.Reason}",
        _ => throw new InvalidOperationException(),
    };

    // ---- the property

    private static async Task CheckAsync(IServiceProvider services, Scenario s)
    {
        var m = Build(s);
        await SeedAsync(services, m);
        var ct = CancellationToken.None;

        foreach (var q in s.Queries)
        {
            var principal = PrincipalOf(m, q, out _);
            var action = NodeActionCatalog.Singles[q.Action];
            var nodeId = m.Ids[q.Node % m.Count];
            var input = InputOf(m, q, action);
            var expected = Oracle(input);

            await using var scope = services.CreateAsyncScope(); // a request of its own: its own cache
            var service = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
            var decision = await service.AuthorizeAsync(principal, NodeActionCatalog.NamesOf(action).Single(), nodeId, ct);
            var where = $"query {q} (node depth {m.DepthOf(q.Node % m.Count)}, action {action})";
            if (Describe(decision) != expected)
                throw new InvalidOperationException($"AuthorizeAsync gave {Describe(decision)}, the oracle {expected}: {where}");

            // Only a user of the PWA gets the AdminAssignment or Superadmin basis; the Token, OAuth client and Device of a superadmin or an admin never do.
            if (decision is AuthorizationDecision.Allowed { Basis: DecisionBasis.AdminAssignment or DecisionBasis.Superadmin } && q.Kind != 0)
                throw new InvalidOperationException($"a principal that is not a user of the PWA got {Describe(decision)}: {where}");

            // The additive contract: the effective actions are the ones the oracle allows, and AuthorizeAsync says the same for each of them.
            var effective = await scope.ServiceProvider.GetRequiredService<IAuthorizationQueries>().GetEffectiveActionsAsync(principal, nodeId, ct);
            var expectedSet = NodeActionCatalog.Singles.Where(a => Oracle(input with { Action = a }).StartsWith("A:", StringComparison.Ordinal))
                .Select(a => NodeActionCatalog.NamesOf(a).Single()).ToHashSet();
            if (!effective.SetEquals(expectedSet))
                throw new InvalidOperationException($"GetEffectiveActionsAsync gave [{string.Join(",", effective.Order())}], the oracle [{string.Join(",", expectedSet.Order())}]: {where}");
        }
    }

    [Fact]
    public async Task AuthorizeAsync_over_PostgreSQL_matches_the_oracle_on_random_worlds()
    {
        await using var rig = await StartAsync();
        var services = rig.Host.Factory.Services;

        // The blocking wait runs on a pool thread: the test has no synchronization context to deadlock on, and the scenarios run one at a time.
        ScenarioGen.Sample(s => Task.Run(() => CheckAsync(services, s)).GetAwaiter().GetResult(), iter: Cases(), seed: Seed, threads: 1, print: s => $"{s}");
    }

    [Fact]
    public async Task The_Host_resolves_the_authorization_graph_and_every_DeviceCloud_service_without_cycles()
    {
        IServiceCollection? collection = null;
        await using var rig = await StartAsync(services => collection = services);
        await using var scope = rig.Host.Factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;

        // The ports Authorization and its two readers talk through: a cycle would throw when the first one is built.
        Assert.NotNull(provider.GetRequiredService<IAuthorizationService>());
        Assert.NotNull(provider.GetRequiredService<IAuthorizationQueries>());
        Assert.NotNull(provider.GetRequiredService<IIdentityQueries>());
        Assert.NotNull(provider.GetRequiredService<DeviceCloud.Storage.Contracts.IStorageQueries>());

        // Every closed registration of a DeviceCloud service (ValidateOnBuild is off in the Host, so resolve them one by one).
        var failures = new List<string>();
        foreach (var d in collection!.Where(d => !d.ServiceType.IsGenericTypeDefinition && !d.IsKeyedService
                     && (d.ServiceType.Namespace?.StartsWith("DeviceCloud.", StringComparison.Ordinal) ?? false)))
        {
            try
            {
                _ = provider.GetServices(d.ServiceType).ToList();
            }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
            {
                failures.Add($"{d.ServiceType.Name}: {e.Message.Split('\n')[0]}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Distinct()));
    }
}

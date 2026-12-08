using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>
/// A small installation the suite of <see cref="IAuthorizationService"/> reasons about: users with a role, Spaces with an owner and a tree of
/// Nodes. It is only a description: each implementation of the port (provisional of E2, real of E3) builds its own storage from it.
/// </summary>
public sealed class AuthorizationWorld
{
    public sealed record WorldNode(Guid Id, Guid? ParentId, Guid SpaceId, string Name, StorageNodeKind Kind, Guid? DeviceId);

    private readonly Dictionary<Guid, GlobalRole> _roles = [];
    private readonly Dictionary<Guid, Guid> _spaceOwners = [];
    private readonly Dictionary<string, WorldNode> _nodes = [];
    private readonly Dictionary<Guid, WorldNode> _byId = [];

    /// <summary>Per Node: the «no inheritance» mark and the ACEs (any principal).</summary>
    public Dictionary<Guid, (bool Cut, List<Ace> Aces)> Acls { get; } = [];

    /// <summary>Group id to its members.</summary>
    public Dictionary<Guid, HashSet<Guid>> Groups { get; } = [];

    /// <summary><c>AdminAssignment(admin, Space, id)</c> and <c>AdminAssignment(admin, User, id)</c>.</summary>
    public HashSet<(Guid Admin, AdminTargetType Type, Guid Target)> Assignments { get; } = [];

    /// <summary>Space id to its name and root Node (kept apart from <see cref="SpaceOwners"/>).</summary>
    public Dictionary<Guid, (string Name, Guid Root)> SpaceInfo { get; } = [];

    /// <summary>Nodes in the trash.</summary>
    public HashSet<Guid> TrashedNodes { get; } = [];

    /// <summary>Users whose status is not <c>Active</c>.</summary>
    public HashSet<Guid> InactiveUsers { get; } = [];

    /// <summary>Stored version of the ACL of each Node (absent: no row yet).</summary>
    public Dictionary<Guid, long> AclVersions { get; } = [];

    /// <summary>Group names (a group without an entry is called <c>g-&lt;id&gt;</c>).</summary>
    public Dictionary<Guid, string> GroupNames { get; } = [];

    /// <summary>Spaces in <c>Deleting</c>.</summary>
    public HashSet<Guid> DeletingSpaces { get; } = [];

    /// <summary>Changes the current owner of a Space (a transfer).</summary>
    public void Transfer(Guid space, Guid newOwner) => _spaceOwners[space] = newOwner;

    /// <summary>Changes the current role of a user.</summary>
    public void SetRole(Guid user, GlobalRole role) => _roles[user] = role;

    public void Grant(string path, AcePrincipal principal, NodeActions allow, NodeActions deny = NodeActions.None)
    {
        var node = this[path];
        if (!Acls.TryGetValue(node, out var acl)) Acls[node] = acl = (false, []);
        acl.Aces.Add(Ace.Create(principal, allow, deny));
    }

    public void Cut(string path) => Acls[this[path]] = (true, Acls.TryGetValue(this[path], out var acl) ? acl.Aces : []);

    public Guid Group(params string[] members)
    {
        var id = Guid.NewGuid();
        Groups[id] = members.Select(Named).ToHashSet();
        return id;
    }

    public IReadOnlyDictionary<Guid, GlobalRole> Roles => _roles;
    public IReadOnlyDictionary<Guid, Guid> SpaceOwners => _spaceOwners;
    public IReadOnlyCollection<WorldNode> Nodes => _byId.Values;

    public Guid UnknownNode { get; } = Guid.NewGuid();

    public Guid User(string name, GlobalRole role)
    {
        var id = Guid.NewGuid();
        _roles[id] = role;
        _names[name] = id;
        return id;
    }

    private readonly Dictionary<string, Guid> _names = [];

    public Guid Named(string user) => _names[user];

    public string NameOf(Guid user) => _names.FirstOrDefault(n => n.Value == user).Key ?? "u" + user.ToString("N")[..6];

    /// <summary>Creates a Space owned by <paramref name="owner"/>; its root Node is registered under the Space name.</summary>
    public Guid Space(string name, Guid owner)
    {
        var space = Guid.NewGuid();
        _spaceOwners[space] = owner;
        var root = Add(name, null, space, StorageNodeKind.Folder, null);
        SpaceInfo[space] = (name, root);
        return space;
    }

    public Guid Folder(string path) => Add(path, StorageNodeKind.Folder, null);

    public Guid File(string path) => Add(path, StorageNodeKind.File, null);

    public Guid DeviceRoot(string path, Guid deviceId) => Add(path, StorageNodeKind.DeviceRoot, deviceId);

    public Guid this[string path] => _nodes[path].Id;

    public WorldNode Get(Guid id) => _byId[id];

    /// <summary>Moves a Node below another one of the same Space (used to change the ancestors between two reads).</summary>
    public void Reparent(string path, string newParent)
    {
        var node = _nodes[path] with { ParentId = _nodes[newParent].Id };
        _nodes[path] = node;
        _byId[node.Id] = node;
    }

    private Guid Add(string path, StorageNodeKind kind, Guid? deviceId)
    {
        var cut = path.LastIndexOf('/');
        var parent = _nodes[cut < 0 ? throw new ArgumentException("a Node hangs below the root of a Space", nameof(path)) : path[..cut]];
        return Add(path, parent.Id, parent.SpaceId, kind, deviceId);
    }

    private Guid Add(string path, Guid? parentId, Guid space, StorageNodeKind kind, Guid? deviceId)
    {
        var node = new WorldNode(Guid.NewGuid(), parentId, space, path[(path.LastIndexOf('/') + 1)..], kind, deviceId);
        _nodes[path] = node;
        _byId[node.Id] = node;
        return node.Id;
    }

    /// <summary>
    /// The installation of the scenarios of issue 0049: "lucia" (user), "pablo" (user), "admin" and "admin2" (admins), "root" (superadmin);
    /// Space "Lucía" (owner lucia) with Fotos/2026/a.jpg, Docs and the DeviceRoot Móvil/DCIM of device <see cref="LuciaDevice"/>;
    /// Space "Pablo" (owner pablo); Space "Admin2" (owner admin2); Space "Root" (owner root).
    /// </summary>
    public static AuthorizationWorld Standard()
    {
        var w = new AuthorizationWorld();
        var lucia = w.User("lucia", GlobalRole.User);
        var pablo = w.User("pablo", GlobalRole.User);
        var admin = w.User("admin", GlobalRole.Admin);
        var admin2 = w.User("admin2", GlobalRole.Admin);
        var root = w.User("root", GlobalRole.Superadmin);

        // Q53: admin manages the Spaces of lucia (a user) through an assignment over the user; nothing over pablo.
        w.Assignments.Add((admin, AdminTargetType.User, lucia));

        w.Space("Lucía", lucia);
        w.Folder("Lucía/Fotos");
        w.Folder("Lucía/Fotos/2026");
        w.File("Lucía/Fotos/2026/a.jpg");
        w.Folder("Lucía/Docs");
        w.DeviceRoot("Lucía/Móvil", LuciaDevice);
        w.Folder("Lucía/Móvil/DCIM");
        w.Space("Pablo", pablo);
        w.Folder("Pablo/Fotos");
        w.Space("Admin", admin);
        w.Folder("Admin/Docs");
        w.Space("Admin2", admin2);
        w.Folder("Admin2/Carpeta");
        w.Space("Root", root);
        w.Folder("Root/Carpeta");
        return w;
    }

    public static readonly Guid LuciaDevice = Guid.Parse("0d0d0d0d-0000-4000-8000-000000000001");
}

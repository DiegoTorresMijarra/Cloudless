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

    /// <summary>Creates a Space owned by <paramref name="owner"/>; its root Node is registered under the Space name.</summary>
    public Guid Space(string name, Guid owner)
    {
        var space = Guid.NewGuid();
        _spaceOwners[space] = owner;
        Add(name, null, space, StorageNodeKind.Folder, null);
        return space;
    }

    public Guid Folder(string path) => Add(path, StorageNodeKind.Folder, null);

    public Guid File(string path) => Add(path, StorageNodeKind.File, null);

    public Guid DeviceRoot(string path, Guid deviceId) => Add(path, StorageNodeKind.DeviceRoot, deviceId);

    public Guid this[string path] => _nodes[path].Id;

    public WorldNode Get(Guid id) => _byId[id];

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

namespace DeviceCloud.Authorization.Domain;

/// <summary>
/// The closed catalogue of actions of ADR-0007 as bit flags. The bit values are part of the database schema (0076): never reorder them.
/// Permissions are explicit, with no implications: <c>write</c> does not imply <c>read</c>.
/// </summary>
[Flags]
public enum NodeActions
{
    None = 0,
    Read = 1,
    Write = 2,
    Delete = 4,
    Restore = 8,
    Move = 16,
    History = 32,
    Share = 64,
    Admin = 128,
    BackupManage = 256,
    TokenIssue = 512,
}

/// <summary>Conversion between <see cref="NodeActions"/> and the names of the ADR-0007 catalogue, plus the fixed sets.</summary>
public static class NodeActionCatalog
{
    private static readonly (string Name, NodeActions Action)[] Entries =
    [
        ("read", NodeActions.Read), ("write", NodeActions.Write), ("delete", NodeActions.Delete), ("restore", NodeActions.Restore),
        ("move", NodeActions.Move), ("history", NodeActions.History), ("share", NodeActions.Share), ("admin", NodeActions.Admin),
        ("backup.manage", NodeActions.BackupManage), ("token.issue", NodeActions.TokenIssue),
    ];

    /// <summary>Every action of the catalogue.</summary>
    public static NodeActions All => NodeActions.Read | NodeActions.Write | NodeActions.Delete | NodeActions.Restore | NodeActions.Move
        | NodeActions.History | NodeActions.Share | NodeActions.Admin | NodeActions.BackupManage | NodeActions.TokenIssue;

    /// <summary><c>share</c>, <c>admin</c> and <c>token.issue</c>: never exercised by a Token, an OAuth client Session or a Device Session.</summary>
    public static NodeActions SensitiveActions => NodeActions.Share | NodeActions.Admin | NodeActions.TokenIssue;

    /// <summary>The ten actions as single flags, in catalogue order.</summary>
    public static IReadOnlyList<NodeActions> Singles { get; } = Entries.Select(e => e.Action).ToArray();

    public static IReadOnlyList<string> Names { get; } = Entries.Select(e => e.Name).ToArray();

    public static bool IsSensitive(NodeActions action) => (action & SensitiveActions) != 0;

    /// <summary>Converts a catalogue name; an unknown name raises <c>invalid_action</c>.</summary>
    public static NodeActions Parse(string name) =>
        TryParse(name, out var action) ? action : throw new AuthorizationDomainException(AuthorizationErrorCodes.InvalidAction, $"Unknown action '{name}'.");

    public static bool TryParse(string? name, out NodeActions action)
    {
        foreach (var e in Entries)
            if (string.Equals(e.Name, name, StringComparison.Ordinal)) { action = e.Action; return true; }
        action = NodeActions.None;
        return false;
    }

    /// <summary>The catalogue name of a single flag.</summary>
    public static string NameOf(NodeActions action)
    {
        foreach (var e in Entries)
            if (e.Action == action) return e.Name;
        throw new AuthorizationDomainException(AuthorizationErrorCodes.InvalidAction, $"{action} is not a single catalogue action.");
    }

    /// <summary>The names of the flags set in a mask, in catalogue order.</summary>
    public static IReadOnlyList<string> NamesOf(NodeActions mask) => Entries.Where(e => (mask & e.Action) != 0).Select(e => e.Name).ToArray();

    /// <summary>Converts a list of names to a mask; any unknown name raises <c>invalid_action</c>.</summary>
    public static NodeActions ParseMany(IEnumerable<string> names) => names.Aggregate(NodeActions.None, (m, n) => m | Parse(n));
}

/// <summary>The Lector, Editor and Gestor templates (authorization.md 2.3, local decision). An ACE stores the explicit actions, never the template name.</summary>
public static class AclTemplates
{
    public static NodeActions Reader => NodeActions.Read | NodeActions.History;
    public static NodeActions Editor => Reader | NodeActions.Write | NodeActions.Delete | NodeActions.Restore | NodeActions.Move;
    public static NodeActions Manager => NodeActionCatalog.All;

    public static IReadOnlyDictionary<string, NodeActions> ByName { get; } =
        new Dictionary<string, NodeActions> { ["Lector"] = Reader, ["Editor"] = Editor, ["Gestor"] = Manager };
}

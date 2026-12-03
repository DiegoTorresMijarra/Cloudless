using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Builds small in-memory trees for the Storage domain tests.</summary>
internal sealed class TreeBuilder
{
    public static readonly DateTimeOffset Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
    public const int MaxDepth = 128;

    public Space Space { get; }
    public Node Root { get; }

    public TreeBuilder(string name = "Space")
    {
        (Space, Root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared,
            new UserId(Guid.NewGuid()), null, null, 30, Now);
    }

    /// <summary>Creates a child; <paramref name="ancestorsOfParent"/> goes from the parent's parent up to the root.</summary>
    public static Node Child(Node parent, IReadOnlyList<Node> ancestorsOfParent, string name, NodeKind kind = NodeKind.Folder) =>
        Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestorsOfParent, MaxDepth,
            kind == NodeKind.DeviceRoot ? new DeviceId(Guid.NewGuid()) : null, Now);
}

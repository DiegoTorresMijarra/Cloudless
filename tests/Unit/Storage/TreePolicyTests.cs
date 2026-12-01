using CsCheck;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

public class TreePolicyTests
{
    private static readonly DateTimeOffset Now = TreeBuilder.Now;
    private static readonly PrincipalRef Pablo = PrincipalRef.ForUser(new UserId(Guid.NewGuid()));

    private static string Code(Action action) => Assert.Throws<StorageDomainException>(action).Code;

    // Escenario: mover un Nodo dentro de su propio subárbol
    [Fact]
    public void Moving_a_folder_into_its_own_subtree_fails_with_invalid_move()
    {
        var t = new TreeBuilder();
        var a = TreeBuilder.Child(t.Root, [], "A");
        var b = TreeBuilder.Child(a, [t.Root], "B");

        Assert.Equal("invalid_move", Code(() => a.MoveTo(b, [a, t.Root], TreeBuilder.MaxDepth, Now)));
        Assert.Equal("invalid_move", Code(() => a.MoveTo(a, [t.Root], TreeBuilder.MaxDepth, Now)));
        Assert.Equal(t.Root.Id, a.ParentId);
    }

    [Fact]
    public void Moving_to_an_unrelated_folder_changes_only_the_parent()
    {
        var t = new TreeBuilder();
        var a = TreeBuilder.Child(t.Root, [], "A");
        var c = TreeBuilder.Child(t.Root, [], "C");
        var later = Now.AddHours(1);

        a.MoveTo(c, [t.Root], TreeBuilder.MaxDepth, later);

        Assert.Equal(c.Id, a.ParentId);
        Assert.Equal("A", a.Name.Value);
        Assert.Equal(later, a.UpdatedAt);
    }

    // Escenario: mover a otro Espacio
    [Fact]
    public void Moving_to_another_Space_fails_with_cross_space_move_not_supported()
    {
        var one = new TreeBuilder("One");
        var two = new TreeBuilder("Two");
        var folder = TreeBuilder.Child(one.Root, [], "F");

        Assert.Equal("cross_space_move_not_supported", Code(() => folder.MoveTo(two.Root, [], TreeBuilder.MaxDepth, Now)));
    }

    // Escenario: Nodo raíz inmutable
    [Fact]
    public void The_root_Node_cannot_be_moved_renamed_or_trashed()
    {
        var t = new TreeBuilder();
        var folder = TreeBuilder.Child(t.Root, [], "F");

        Assert.Equal("root_node_immutable", Code(() => t.Root.MoveTo(folder, [t.Root], TreeBuilder.MaxDepth, Now)));
        Assert.Equal("root_node_immutable", Code(() => t.Root.Rename(NodeName.Create("Other"), Now)));
        Assert.Equal("root_node_immutable", Code(() => t.Root.Trash(Pablo, t.Root.Id, Now)));
        Assert.False(t.Root.IsTrashed);
    }

    // Escenario: DeviceRoot dentro de otro DeviceRoot
    [Fact]
    public void A_DeviceRoot_cannot_be_created_or_moved_under_a_DeviceRoot()
    {
        var t = new TreeBuilder();
        var device = TreeBuilder.Child(t.Root, [], "PC", NodeKind.DeviceRoot);
        var inner = TreeBuilder.Child(device, [t.Root], "Docs");
        var other = TreeBuilder.Child(t.Root, [], "Phone", NodeKind.DeviceRoot);

        Assert.Equal("device_root_nesting", Code(() => TreeBuilder.Child(device, [t.Root], "Nested", NodeKind.DeviceRoot)));
        Assert.Equal("device_root_nesting", Code(() => TreeBuilder.Child(inner, [device, t.Root], "Nested", NodeKind.DeviceRoot)));
        Assert.Equal("device_root_nesting", Code(() => other.MoveTo(device, [t.Root], TreeBuilder.MaxDepth, Now)));
    }

    [Fact]
    public void A_folder_that_contains_a_DeviceRoot_cannot_move_under_a_DeviceRoot()
    {
        var t = new TreeBuilder();
        var device = TreeBuilder.Child(t.Root, [], "PC", NodeKind.DeviceRoot);
        var holder = TreeBuilder.Child(t.Root, [], "Holder");

        Assert.Equal("device_root_nesting",
            Code(() => holder.MoveTo(device, [t.Root], TreeBuilder.MaxDepth, Now, subtreeHasDeviceRoot: true)));
        holder.MoveTo(device, [t.Root], TreeBuilder.MaxDepth, Now); // no DeviceRoot below: allowed
    }

    // Escenario: Nodo en la papelera
    [Fact]
    public void A_trashed_folder_admits_no_child_rename_or_move()
    {
        var t = new TreeBuilder();
        var folder = TreeBuilder.Child(t.Root, [], "F");
        var other = TreeBuilder.Child(t.Root, [], "O");
        folder.Trash(Pablo, folder.Id, Now);

        Assert.Equal("node_in_trash", Code(() => TreeBuilder.Child(folder, [t.Root], "child")));
        Assert.Equal("node_in_trash", Code(() => folder.Rename(NodeName.Create("G"), Now)));
        Assert.Equal("node_in_trash", Code(() => folder.MoveTo(other, [t.Root], TreeBuilder.MaxDepth, Now)));
        Assert.Equal("node_in_trash", Code(() => other.MoveTo(folder, [t.Root], TreeBuilder.MaxDepth, Now)));
        Assert.Equal("node_in_trash", Code(folder.EnsureAcceptsVersions));
    }

    [Fact]
    public void Trashing_records_who_when_and_the_trash_root_and_restoring_clears_it()
    {
        var t = new TreeBuilder();
        var folder = TreeBuilder.Child(t.Root, [], "F");
        var child = TreeBuilder.Child(folder, [t.Root], "c");

        folder.Trash(Pablo, folder.Id, Now);
        child.Trash(Pablo, folder.Id, Now);

        Assert.Equal(NodeState.Trashed, child.State);
        Assert.Equal(folder.Id, child.TrashRootId);
        Assert.Equal(Pablo, child.TrashedBy);
        Assert.Equal(Now, child.TrashedAt);
        Assert.Equal("node_in_trash", Code(() => folder.Trash(Pablo, folder.Id, Now)));

        child.Restore(Now.AddDays(1));

        Assert.Equal(NodeState.Active, child.State);
        Assert.Null(child.TrashRootId);
        Assert.Null(child.TrashedAt);
        Assert.Equal("not_in_trash", Code(() => child.Restore(Now)));
    }

    // Reglas de §2.2 sin escenario propio
    [Fact]
    public void A_File_cannot_hold_children()
    {
        var t = new TreeBuilder();
        var file = TreeBuilder.Child(t.Root, [], "f.txt", NodeKind.File);
        var folder = TreeBuilder.Child(t.Root, [], "F");

        Assert.Equal("parent_not_folder", Code(() => TreeBuilder.Child(file, [t.Root], "x")));
        Assert.Equal("parent_not_folder", Code(() => folder.MoveTo(file, [t.Root], TreeBuilder.MaxDepth, Now)));
    }

    [Fact]
    public void Depth_is_limited_by_MaxNodeDepth_including_the_height_of_a_moved_subtree()
    {
        var t = new TreeBuilder();
        var d1 = TreeBuilder.Child(t.Root, [], "d1");
        var d2 = TreeBuilder.Child(d1, [t.Root], "d2");
        var loose = TreeBuilder.Child(t.Root, [], "loose");

        // depth(root)=0, d1=1, d2=2: a child of d2 is at depth 3.
        Assert.Equal("max_depth_exceeded",
            Code(() => Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create("x"), d2, [d1, t.Root], 2, null, Now)));
        Node.CreateChild(NodeId.New(), NodeKind.Folder, NodeName.Create("x"), d2, [d1, t.Root], 3, null, Now);

        // moved under d2 with a subtree of height 2: its deepest node is at depth 3 + 2 = 5.
        Assert.Equal("max_depth_exceeded", Code(() => loose.MoveTo(d2, [d1, t.Root], 4, Now, subtreeHeight: 2)));
        loose.MoveTo(d2, [d1, t.Root], 5, Now, subtreeHeight: 2);
    }

    [Fact]
    public void Renaming_changes_the_name_and_keeps_the_parent()
    {
        var t = new TreeBuilder();
        var f = TreeBuilder.Child(t.Root, [], "a");

        f.Rename(NodeName.Create("B"), Now.AddMinutes(1));

        Assert.Equal("B", f.Name.Value);
        Assert.Equal("B", f.Name.NormalizedName);
        Assert.Equal(t.Root.Id, f.ParentId);
    }

    [Fact]
    public void A_name_collides_with_an_active_sibling_but_not_with_a_trashed_one_nor_with_itself()
    {
        var t = new TreeBuilder();
        var a = TreeBuilder.Child(t.Root, [], "Foto.JPG", NodeKind.File);
        var b = TreeBuilder.Child(t.Root, [], "other", NodeKind.File);

        Assert.Equal("name_conflict", Code(() => TreePolicy.EnsureNameAvailable(NodeName.Create("foto.jpg"), [a, b])));
        TreePolicy.EnsureNameAvailable(NodeName.Create("foto.jpg"), [a, b], except: a.Id);
        a.Trash(Pablo, a.Id, Now);
        TreePolicy.EnsureNameAvailable(NodeName.Create("foto.jpg"), [a, b]);
    }

    [Fact]
    public void Names_with_the_same_NormalizedName_always_collide()
    {
        var t = new TreeBuilder();
        Gen.String[Gen.Char["abcxyzéñ"], 1, 20].Sample(text =>
        {
            var existing = TreeBuilder.Child(t.Root, [], text, NodeKind.File);
            var candidate = NodeName.Create(text.ToUpperInvariant());
            return Assert.Throws<StorageDomainException>(() => TreePolicy.EnsureNameAvailable(candidate, [existing])).Code == "name_conflict";
        }, iter: 200);
    }

    [Fact]
    public void The_Space_is_created_with_a_root_Node_named_like_the_Space()
    {
        var owner = new UserId(Guid.NewGuid());
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Familia"), SpaceKind.Personal, owner, null, null, 30, Now);

        Assert.Equal(space.RootNodeId, root.Id);
        Assert.Equal(space.Id, root.SpaceId);
        Assert.Equal(NodeKind.Folder, root.Kind);
        Assert.Null(root.ParentId);
        Assert.True(root.IsRoot);
        Assert.Equal("Familia", root.Name.Value);
        Assert.Equal(NodeState.Active, root.State);
        Assert.Equal(SpaceState.Active, space.State);
        Assert.Null(space.OwnerInactiveSince);
        Assert.Equal(owner, space.OwnerUserId);
    }

    [Theory]
    [InlineData(-1L, 30, "invalid_quota")]
    [InlineData(null, 0, "invalid_trash_days")]
    [InlineData(null, 3651, "invalid_trash_days")]
    public void Space_quota_and_trash_days_are_validated(long? quota, int trashDays, string code)
    {
        Assert.Equal(code, Code(() => Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("S"), SpaceKind.Shared,
            new UserId(Guid.NewGuid()), null, quota, trashDays, Now)));
    }
}

namespace DeviceCloud.Mcp;

public enum McpToolCost
{
    Cheap,

    /// <summary>Counts against <c>ExpensiveCallsPerMinute</c> and <c>MaxConcurrentExpensiveCalls</c>.</summary>
    Expensive,
}

/// <summary>The cost class of every tool of the catalog (mcp.md 8); a tool without one fails a unit test.</summary>
public static class McpToolCosts
{
    public static IReadOnlyDictionary<string, McpToolCost> All { get; } = new Dictionary<string, McpToolCost>(StringComparer.Ordinal)
    {
        ["set_acl"] = McpToolCost.Cheap,
        ["issue_token"] = McpToolCost.Cheap,
        ["manage_user"] = McpToolCost.Cheap,
        ["get_approval"] = McpToolCost.Cheap,
        ["cancel_approval"] = McpToolCost.Cheap,
        ["backup_status"] = McpToolCost.Cheap,
        ["list_backup_runs"] = McpToolCost.Cheap,
        ["get_backup_run"] = McpToolCost.Cheap,
        ["run_backup_job"] = McpToolCost.Cheap,
        ["create_backup_job"] = McpToolCost.Cheap,
        ["update_backup_job"] = McpToolCost.Cheap,
        ["delete_backup_job"] = McpToolCost.Cheap,
        ["cancel_backup_run"] = McpToolCost.Cheap,
        ["list_roots"] = McpToolCost.Cheap,
        ["list_children"] = McpToolCost.Cheap,
        ["get_node"] = McpToolCost.Cheap,
        ["list_versions"] = McpToolCost.Cheap,
        ["storage_usage"] = McpToolCost.Cheap,
        ["create_folder"] = McpToolCost.Cheap,
        ["move_node"] = McpToolCost.Cheap,
        ["restore_version"] = McpToolCost.Cheap,
        ["restore_from_trash"] = McpToolCost.Cheap,
        ["delete_node"] = McpToolCost.Cheap,
        ["delete_version"] = McpToolCost.Cheap,
        ["purge_trash"] = McpToolCost.Cheap,
        ["search_files"] = McpToolCost.Expensive,
        ["read_text"] = McpToolCost.Expensive,
        ["get_metadata"] = McpToolCost.Expensive,
        ["write_file"] = McpToolCost.Expensive,
        ["run_export"] = McpToolCost.Expensive, // E10
        ["run_replica"] = McpToolCost.Expensive, // E11
    };
}

namespace DeviceCloud.Approvals.Contracts;

/// <summary>Names of operations that no module registers yet.</summary>
public static class ReservedOperations
{
    /// <summary>
    /// The operation of the tool <c>configure_replication</c>, reserved for the Replication module (ADR-0031). Replication will register
    /// an <see cref="IApprovalOperation"/> with this name, <see cref="ApprovalOperationKind.ApprovalOnly"/> and
    /// <see cref="IApprovalOperation.RequiresReauthentication"/> true, and add its <c>[ApprovalOnly]</c> tool to the MCP adapter. Until
    /// then there is no tool: a call to it is the JSON-RPC error of an unknown tool.
    /// </summary>
    public const string ConfigureReplication = "replication.configure";
}

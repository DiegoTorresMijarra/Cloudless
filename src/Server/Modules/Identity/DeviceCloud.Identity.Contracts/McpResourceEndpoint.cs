namespace DeviceCloud.Identity.Contracts;

/// <summary>
/// Endpoint metadata that marks the MCP resource (identity.md 15.3): only an endpoint that carries it takes a <c>dc_ai_</c> Token. Without it,
/// and when no endpoint was resolved, the credential is refused.
/// </summary>
public sealed class McpResourceEndpoint;

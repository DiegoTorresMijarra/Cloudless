using System.Text.Json;

namespace DeviceCloud.Approvals.Contracts;

/// <summary>The <c>paramsHash</c> of approvals.md, for who needs it outside the module (the audit of a tool call).</summary>
public interface IParamsHasher
{
    /// <summary>SHA-256 (lowercase hex) of the RFC 8785 form, or <c>null</c> when the value has none.</summary>
    string? Hash(JsonElement parameters);
}

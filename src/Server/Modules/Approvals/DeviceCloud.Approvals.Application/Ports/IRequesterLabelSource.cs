using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Approvals.Application.Ports;

/// <summary>The name of a Token or the display name of an authorized client, to be stored as it is with the request.</summary>
public interface IRequesterLabelSource
{
    Task<string?> GetAsync(AiCredentialRef credential, CancellationToken ct);
}

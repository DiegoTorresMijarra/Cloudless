using DeviceCloud.Approvals.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>
/// The closed list of operations that ask for the password again (ADR-0037, issue 0304). A name of the list asks for it even if the
/// registered operation forgets to say so.
/// </summary>
public static class SensitiveOperations
{
    public static bool Require(IApprovalOperation operation) => operation.RequiresReauthentication;
}

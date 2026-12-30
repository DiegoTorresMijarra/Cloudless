using DeviceCloud.Approvals.Application.Ports;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceCloud.Approvals.Infrastructure;

public sealed class DataProtectionConfirmations(IDataProtectionProvider provider) : IConfirmationProtector
{
    public string Protect(ConfirmationPayload payload, TimeSpan lifetime) => provider.ToString()!;

    public UnprotectedConfirmation? Unprotect(string token) => null;
}

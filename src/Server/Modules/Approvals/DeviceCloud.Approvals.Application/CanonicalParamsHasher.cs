using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;

namespace DeviceCloud.Approvals.Application;

public sealed class CanonicalParamsHasher : IParamsHasher
{
    public string? Hash(JsonElement parameters)
    {
        try
        {
            return CanonicalJson.Hash(CanonicalJson.Canonicalize(parameters));
        }
        catch (CanonicalJsonException)
        {
            return null;
        }
    }
}

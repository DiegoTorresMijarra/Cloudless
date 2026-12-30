using DeviceCloud.Approvals.Contracts;

namespace DeviceCloud.Approvals.Application.Requests;

/// <summary>The registered operations by name. A repeated name is a programming error.</summary>
public sealed class ApprovalOperations
{
    private readonly Dictionary<string, IApprovalOperation> _byName = new(StringComparer.Ordinal);

    public ApprovalOperations(IEnumerable<IApprovalOperation> operations)
    {
        foreach (var operation in operations)
        {
            if (!_byName.TryAdd(operation.Operation, operation))
                throw new InvalidOperationException($"The approval operation '{operation.Operation}' is registered twice.");
        }
    }

    public IApprovalOperation? Find(string operation) => _byName.GetValueOrDefault(operation);
}

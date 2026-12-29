using System.Text.Json;
using DeviceCloud.Approvals.Domain;

namespace DeviceCloud.Unit.Tests.Approvals;

internal static class ApprovalFixtures
{
    public static readonly DateTimeOffset Ten = new(2027, 1, 10, 10, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    public static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Credential = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Session = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid Instance = Guid.Parse("44444444-4444-4444-4444-444444444444");

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static NewApprovalRequest Draft(string parameters = """{"nodeId":"n1"}""") =>
        new(Owner, RequesterKind.Token, Credential, "Asistente", "storage.trash_node",
            Json(parameters), Json("""[{"id":"n1","version":3}]"""), [Guid.NewGuid()], "Enviar a la papelera «informe.pdf»");

    public static ApprovalRequest Pending() => ApprovalRequest.Create(Draft(), Lifetime, Ten);

    /// <summary>A request taken to <paramref name="status"/> through the domain's own transitions.</summary>
    public static ApprovalRequest In(ApprovalStatus status)
    {
        var request = Pending();
        var at = Ten.AddMinutes(30);
        switch (status)
        {
            case ApprovalStatus.Pending:
                break;
            case ApprovalStatus.Executing:
                request.Approve(Owner, Session, Instance, false, at);
                break;
            case ApprovalStatus.Succeeded:
                request.Approve(Owner, Session, Instance, false, at);
                request.Succeed(Instance, Json("""{"ok":true}"""), at);
                break;
            case ApprovalStatus.Failed:
                request.Approve(Owner, Session, Instance, false, at);
                request.Fail(Instance, "busy", null, at);
                break;
            case ApprovalStatus.Interrupted:
                request.Approve(Owner, Session, Instance, false, at);
                request.Interrupt(at);
                break;
            case ApprovalStatus.Rejected:
                request.Reject(Owner, Session, at);
                break;
            case ApprovalStatus.Cancelled:
                request.Cancel(null, at);
                break;
            case ApprovalStatus.Expired:
                request.Expire(Ten + Lifetime);
                break;
        }

        return request;
    }
}

using System.Text;
using System.Text.Encodings.Web;

namespace S2.McpServer.Mcp;

/// <summary>Simulated PWA: the owner decides here, out of the reach of the MCP client.</summary>
public static class ApprovalEndpoints
{
    public static void MapSpikeApprovalEndpoints(this WebApplication app)
    {
        app.MapGet("/spike/approvals", (HttpRequest request, ApprovalStore approvals, SpikeSettings settings) =>
            settings.IsPassword(request.Headers["X-Spike-Password"])
                ? Results.Ok(approvals.All.Select(approval => new
                {
                    id = approval.Id,
                    state = approval.State.ToString(),
                    text = approval.Text,
                    createdAt = approval.CreatedAt,
                }))
                : Results.Unauthorized());

        app.MapPost("/spike/approvals/{id}/{decision}", (
            string id, string decision, HttpRequest request, ApprovalStore approvals, SpikeSettings settings,
            ILogger<ApprovalStore> logger) =>
            !settings.IsPassword(request.Headers["X-Spike-Password"])
                ? Results.Unauthorized()
                : Results.StatusCode(Decide(approvals, logger, id, decision)));

        // The page behind approvalUrl: the same decision, from a browser.
        app.MapGet("/approvals/{id}", (string id, ApprovalStore approvals) => approvals.Find(id) is { } approval
            ? Page(approval, null)
            : Results.NotFound());
        app.MapPost("/approvals/{id}", async (
            string id, HttpRequest request, ApprovalStore approvals, SpikeSettings settings,
            ILogger<ApprovalStore> logger) =>
        {
            var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
            if (!settings.IsPassword(form["password"].ToString()))
            {
                return Results.Unauthorized();
            }

            var status = Decide(approvals, logger, id, form["decision"].ToString());
            return approvals.Find(id) is { } approval
                ? Page(approval, status == StatusCodes.Status200OK ? "Hecho." : "No se puede decidir.")
                : Results.NotFound();
        });
    }

    private static int Decide(ApprovalStore approvals, ILogger logger, string id, string decision)
    {
        if (decision is not ("approve" or "reject") || approvals.Find(id) is not { } approval)
        {
            return StatusCodes.Status404NotFound;
        }

        if (!approvals.TryDecide(approval, decision == "approve"))
        {
            return StatusCodes.Status409Conflict;
        }

        logger.LogInformation("approval {Decision} id={ApprovalId}", decision, approval.Id);
        return StatusCodes.Status200OK;
    }

    private static IResult Page(Approval approval, string? notice)
    {
        var html = HtmlEncoder.Default;
        var page = new StringBuilder("<!doctype html><html lang=\"es\"><meta charset=\"utf-8\"><title>Aprobación</title>")
            .Append("<h1>Solicitud de aprobación</h1><p>").Append(html.Encode(approval.Text))
            .Append("</p><p>Estado: ").Append(approval.State switch
            {
                ApprovalState.Pending => "pendiente",
                ApprovalState.Approved => "aprobada",
                ApprovalState.Rejected => "rechazada",
                ApprovalState.Executed => "ejecutada",
                _ => "cancelada",
            }).Append("</p>");
        if (notice is not null)
        {
            page.Append("<p>").Append(html.Encode(notice)).Append("</p>");
        }

        if (approval.State == ApprovalState.Pending)
        {
            page.Append("<form method=\"post\"><label>Contraseña del spike <input type=\"password\" name=\"password\">")
                .Append("</label><button name=\"decision\" value=\"approve\">Aprobar</button>")
                .Append("<button name=\"decision\" value=\"reject\">Rechazar</button></form>");
        }

        return Results.Content(page.Append("</html>").ToString(), "text/html; charset=utf-8");
    }
}

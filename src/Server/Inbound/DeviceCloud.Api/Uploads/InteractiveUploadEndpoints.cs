using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Uploads;

public static class InteractiveUploadEndpoints
{
    public static IEndpointRouteBuilder MapInteractiveUploadEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/uploads");
        group.MapPost("/interactive", () => Results.StatusCode(StatusCodes.Status501NotImplemented));
        group.MapDelete("/interactive/{batchId:guid}", (Guid batchId) => Results.StatusCode(StatusCodes.Status501NotImplemented));
        group.MapPost("/{uploadId}/cancel", (string uploadId) => Results.StatusCode(StatusCodes.Status501NotImplemented));
        group.MapGet("/limits", () => Results.StatusCode(StatusCodes.Status501NotImplemented));
        return app;
    }
}

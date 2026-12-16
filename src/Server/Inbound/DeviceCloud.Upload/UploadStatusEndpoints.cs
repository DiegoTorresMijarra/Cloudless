using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Upload;

public static class UploadStatusEndpointExtensions
{
    public const string BasePath = "/api/uploads";

    /// <summary>REST side of the uploads (ingest.md 7.2): the state of an upload and the retry of its finalization.</summary>
    public static IEndpointRouteBuilder MapUploadStatusEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(BasePath + "/{uploadId}", (string uploadId) => Results.NoContent());
        app.MapPost(BasePath + "/{uploadId}/finalize", (string uploadId) => Results.NoContent());
        return app;
    }
}

using DeviceCloud.Ingest.Application.Tus;
using Microsoft.AspNetCore.Http;

namespace DeviceCloud.Upload;

/// <summary>What the wrapper middleware learned about the request and the store needs: the calling Device and a small cache of the last answer per resource.</summary>
internal sealed class TusRequestContext(TusCaller caller)
{
    public const string ItemsKey = "DeviceCloud.Upload.TusRequest";

    public TusCaller Caller { get; } = caller;
    public Dictionary<string, DateTimeOffset> Expires { get; } = [];

    /// <summary>Hook for finalization (issue 0116): set by the store when the last byte arrived. The wrapper reads it after <c>next()</c>.</summary>
    public string? CompletedUploadId { get; set; }

    /// <summary>A refusal of a creation-with-upload, which tusdotnet swallows (it answers 201): the wrapper rewrites the response with it.</summary>
    public TusFailure? CreationRefusal { get; set; }

    public static TusRequestContext Of(HttpContext http) => (TusRequestContext)http.Items[ItemsKey]!;
}

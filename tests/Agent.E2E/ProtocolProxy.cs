using System.Net;
using System.Text;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.E2E;

/// <summary>
/// Stands for a server whose minimum protocol is 2: the server has no setting for it, so once <see cref="Reject"/> is set this proxy
/// answers the protocol paths as the server's version filter would.
/// </summary>
public sealed class ProtocolProxy : IDisposable
{
    private static readonly string[] ProtocolPaths = ["/api/backup/device", "/api/backup/runs", "/api/uploads", "/uploads"];
    private readonly HttpListener _listener = new();
    private readonly HttpClient _upstream;

    public ProtocolProxy(string server)
    {
        _upstream = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(server) };
        Url = $"http://localhost:{Host.FreePort()}";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = ServeAsync();
    }

    public string Url { get; }

    public bool Reject { get; set; }

    public int Rejected { get; private set; }

    public void Dispose()
    {
        _listener.Close();
        _upstream.Dispose();
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            try
            {
                await ForwardAsync(await _listener.GetContextAsync());
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private async Task ForwardAsync(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        if (Reject && ProtocolPaths.Any(p => request.Url!.AbsolutePath.StartsWith(p, StringComparison.Ordinal)))
        {
            Rejected++;
            var body = Encoding.UTF8.GetBytes("{\"code\":\"protocol_unsupported\",\"minimum\":2,\"current\":2}");
            response.StatusCode = 426;
            response.ContentType = "application/json";
            response.AddHeader(ProtocolHeaders.ProtocolMin, "2");
            response.AddHeader(ProtocolHeaders.ProtocolMax, "2");
            await response.OutputStream.WriteAsync(body);
            response.Close();
            return;
        }

        using var forwarded = new HttpRequestMessage(new HttpMethod(request.HttpMethod), request.RawUrl);
        if (request.HasEntityBody)
        {
            var buffer = new MemoryStream();
            await request.InputStream.CopyToAsync(buffer);
            forwarded.Content = new ByteArrayContent(buffer.ToArray());
        }

        foreach (var name in request.Headers.AllKeys)
            if (name is not null && name is not ("Host" or "Connection" or "Content-Length" or "Transfer-Encoding" or "Expect")
                && !forwarded.Headers.TryAddWithoutValidation(name, request.Headers[name]))
                forwarded.Content?.Headers.TryAddWithoutValidation(name, request.Headers[name]);
        using var answer = await _upstream.SendAsync(forwarded);
        response.StatusCode = (int)answer.StatusCode;
        foreach (var header in answer.Headers.Concat(answer.Content.Headers))
            if (header.Key is not ("Transfer-Encoding" or "Content-Length" or "Connection" or "Keep-Alive"))
                response.Headers[header.Key] = string.Join(", ", header.Value);
        var content = await answer.Content.ReadAsByteArrayAsync();
        if (content.Length > 0)
            await response.OutputStream.WriteAsync(content);
        response.Close();
    }
}

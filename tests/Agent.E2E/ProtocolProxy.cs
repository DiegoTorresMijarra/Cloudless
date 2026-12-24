using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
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

    /// <summary>Everything that crossed the proxy (headers and bodies, both ways): where a test learns the real secrets.</summary>
    public ConcurrentQueue<string> Traffic { get; } = new();

    /// <summary>Answers the protocol paths with a 500 that reflects the request, as a careless error page would.</summary>
    public bool Echo { get; set; }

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
                var context = await _listener.GetContextAsync();
                try
                {
                    await ForwardAsync(context);
                }
                catch (Exception e) when (e is not (HttpListenerException or ObjectDisposedException))
                {
                    Console.WriteLine($"PROXYFAIL {context.Request.HttpMethod} {context.Request.Url!.AbsolutePath}: {e}");
                    throw;
                }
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

        if (Echo && ProtocolPaths.Any(p => request.Url!.AbsolutePath.StartsWith(p, StringComparison.Ordinal)))
        {
            var reflected = $"Authorization: {request.Headers["Authorization"]}";
            Traffic.Enqueue(reflected);
            response.StatusCode = 500;
            response.ContentType = "application/problem+json";
            await response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(
                new { title = reflected, detail = reflected, code = reflected }));
            response.Close();
            return;
        }

        using var forwarded = new HttpRequestMessage(new HttpMethod(request.HttpMethod), request.RawUrl);
        if (request.HasEntityBody)
        {
            var buffer = new MemoryStream();
            await request.InputStream.CopyToAsync(buffer);
            forwarded.Content = new ByteArrayContent(buffer.ToArray());
            Traffic.Enqueue(Encoding.Latin1.GetString(buffer.ToArray()));
        }

        Traffic.Enqueue($"Authorization: {request.Headers["Authorization"]}");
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
        Traffic.Enqueue(Encoding.Latin1.GetString(content));
        if (content.Length > 0)
            await response.OutputStream.WriteAsync(content);
        response.Close();
    }
}

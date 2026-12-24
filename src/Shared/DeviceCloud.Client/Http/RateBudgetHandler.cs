using System.Net;
using System.Text.Json;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Client.Http;

/// <summary>
/// Keeps each family of requests under <c>RateBudgetFraction</c> of the limit the server publishes (cliente-dotnet.md 3). The content
/// budgets of restore and export are open until the server publishes their limits.
/// </summary>
internal sealed class RateBudgetHandler(ChannelState state, TimeProvider time, double fraction) : DelegatingHandler
{
    private readonly RequestBudget _backup = new(time, fraction, published: 60);
    private readonly RequestBudget _transfers = new(time, fraction, published: 600);
    private readonly RequestBudget _restoreContent = new(time, fraction, published: null);
    private readonly RequestBudget _exportContent = new(time, fraction, published: null);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var route = state.Route(request);
        if (route is not null && Budget(route) is { } budget)
            await budget.AcquireAsync(cancellationToken).ConfigureAwait(false);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (route == "api/backup/protocol" && response.StatusCode == HttpStatusCode.OK)
            await Learn(response, cancellationToken).ConfigureAwait(false);
        return response;
    }

    private RequestBudget? Budget(string route) =>
        Routes.IsTransfer(route) ? _transfers
        : Routes.IsBackupRequest(route) ? _backup
        : Routes.IsRestoreContent(route) ? _restoreContent
        : Routes.IsExportContent(route) ? _exportContent
        : null;

    private async Task Learn(HttpResponseMessage response, CancellationToken ct)
    {
        await response.Content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("limits", out var element)
                || element.Deserialize<ProtocolLimits>(ProtocolJson.Options) is not { } limits)
                return;
            _backup.Publish(Positive(limits.RequestsPerMinute));
            _transfers.Publish(Positive(limits.TusRequestsPerMinute));
            _restoreContent.Publish(Positive(limits.RestoreRequestsPerMinute));
            // Not part of ProtocolLimits yet.
            if (element.TryGetProperty("exportContentRequestsPerMinute", out var export) && export.TryGetInt32(out var perMinute))
                _exportContent.Publish(Positive(perMinute));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Not the expected document: the current budgets stay.
        }
    }

    private static int? Positive(int limit) => limit > 0 ? limit : null;
}

/// <summary>At most <c>floor(published * fraction)</c> requests in any window of one minute.</summary>
internal sealed class RequestBudget(TimeProvider time, double fraction, int? published)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<long> _sent = new();
    private int? _allowed = Allowed(published, fraction);

    public void Publish(int? limit)
    {
        if (limit is null)
            return;
        lock (_sent)
            _allowed = Allowed(limit, fraction);
    }

    public async Task AcquireAsync(CancellationToken ct)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_sent)
            {
                while (_sent.Count > 0 && time.GetElapsedTime(_sent.Peek()) >= Window)
                    _sent.Dequeue();
                if (_allowed is not { } allowed || _sent.Count < allowed)
                {
                    _sent.Enqueue(time.GetTimestamp());
                    return;
                }
                wait = Window - time.GetElapsedTime(_sent.Peek());
            }
            await Task.Delay(wait, time, ct).ConfigureAwait(false);
        }
    }

    private static int? Allowed(int? published, double fraction) =>
        published is { } limit ? Math.Max(1, (int)(limit * fraction)) : null;
}

using System.Globalization;
using System.Net;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

/// <summary>Asks for the Jobs of the device and keeps the copy that is followed without network (agente-pc.md 5).</summary>
public sealed class JobsPoller(IBackupProtocolClient client, IAgentStateStore store, TimeProvider time, SchedulerOptions? options = null, Action<string>? log = null)
{
    private const string ClockNote = "clockSkew";
    private const string LinkNote = "relinkRequired";
    private const string ProtocolNote = "protocolUnsupported";

    private readonly SchedulerOptions _options = options ?? new();

    public async Task<PollResult> PollAsync(CancellationToken cancellationToken = default)
    {
        var result = await AskAsync(cancellationToken).ConfigureAwait(false);

        // Only with a list of the Jobs that was received well: what it does not name is on its way to being forgotten.
        if (result is PollResult.Updated or PollResult.NotModified)
        {
            var listed = (await store.GetJobCopiesAsync(cancellationToken).ConfigureAwait(false)).Select(c => c.JobId).ToList();
            await store.PruneAsync(listed, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<PollResult> AskAsync(CancellationToken cancellationToken)
    {
        var eTag = await store.GetConfigAsync(AgentConfigKeys.JobsETag, cancellationToken).ConfigureAwait(false);
        try
        {
            var answer = await client.GetJobsAsync(eTag, cancellationToken).ConfigureAwait(false);
            await store.RemoveStatusNoteAsync(ProtocolNote, cancellationToken).ConfigureAwait(false);
            if (answer.NotModified)
                return PollResult.NotModified;
            if (answer.Value?.Jobs is null)
                throw new InvalidDataException("The answer carries no list of Jobs.");
            await KeepAsync(answer.Value!, answer.ETag, cancellationToken).ConfigureAwait(false);
            return PollResult.Updated;
        }
        catch (ProtocolException e) when (e.Code == "invalid_grant" || e.Status == HttpStatusCode.Unauthorized)
        {
            await store.SetConfigAsync(new Dictionary<string, string?> { [AgentConfigKeys.CredentialState] = "RelinkRequired" }, cancellationToken)
                .ConfigureAwait(false);
            await NoteAsync(LinkNote, StatusSeverity.Error, "{}", cancellationToken).ConfigureAwait(false);
            log?.Invoke("The server does not accept the session: the device has to be linked again.");
            return PollResult.RelinkRequired;
        }
        catch (ProtocolException e) when (e.Status == HttpStatusCode.UpgradeRequired)
        {
            // The body of the problem names the versions.
            await NoteAsync(ProtocolNote, StatusSeverity.Error, e.Problem?.GetRawText() ?? "{}", cancellationToken).ConfigureAwait(false);
            log?.Invoke("The server does not support the protocol version of this agent: update it.");
            return PollResult.ProtocolUnsupported;
        }
        catch (Exception e) when (e is HttpRequestException or ProtocolException or IOException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            log?.Invoke($"The jobs could not be read, the last copy is followed: {e.Message}");
            return PollResult.Unavailable;
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException)
        {
            // For instance a proxy that answers 200 with a page. Only the type: the message may quote the body.
            log?.Invoke($"The answer of the jobs could not be understood, the last copy is followed: {e.GetType().Name}");
            return PollResult.Unavailable;
        }
    }

    private async Task KeepAsync(DeviceJobsResponse response, string? eTag, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var known = (await store.GetJobCopiesAsync(ct).ConfigureAwait(false)).Select(c => c.JobId).ToHashSet();
        var copies = response.Jobs
            .Select(j => new JobCopy(j.Id, j.Revision, j.Enabled, JsonSerializer.Serialize(j, ProtocolJson.Options), now))
            .ToList();

        var values = new Dictionary<string, string?>
        {
            [AgentConfigKeys.UploadBandwidthLimitBytesPerSecond] =
                response.Device?.UploadBandwidthLimitBytesPerSecond?.ToString(CultureInfo.InvariantCulture),
        };
        foreach (var copy in copies.Where(c => !known.Remove(c.JobId)))
            values[DueJobQueue.RegisteredKey(copy.JobId)] = now.ToString("O", CultureInfo.InvariantCulture);
        foreach (var gone in known)
        {
            values[DueJobQueue.RegisteredKey(gone)] = null;
            values[DueJobQueue.ClockAnchorKey(gone)] = null;
        }

        // The marks first: the ETag goes with the copies, and a stop in between asks for them again.
        await store.SetConfigAsync(values, ct).ConfigureAwait(false);
        await store.ReplaceJobCopiesAsync(copies, eTag, ct).ConfigureAwait(false);

        var skew = (now - response.ServerTime).Duration();
        if (skew <= _options.ClockSkewWarning)
            await store.RemoveStatusNoteAsync(ClockNote, ct).ConfigureAwait(false);
        else
        {
            await NoteAsync(ClockNote, StatusSeverity.Warning, JsonSerializer.Serialize(new { seconds = (long)skew.TotalSeconds }), ct)
                .ConfigureAwait(false);
            log?.Invoke($"The clock of this device differs from the server's by {skew}.");
        }
    }

    private Task NoteAsync(string key, StatusSeverity severity, string json, CancellationToken ct) =>
        store.SaveStatusNoteAsync(new StatusNote(key, severity, json, time.GetUtcNow()), ct);
}

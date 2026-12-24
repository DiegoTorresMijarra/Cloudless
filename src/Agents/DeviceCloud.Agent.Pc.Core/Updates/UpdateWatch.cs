using System.Globalization;
using System.Net;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Updates;

/// <summary>
/// Looks at the catalogue of the agent packages (agente-pc.md 10). It never downloads anything, and nothing the server says in it is
/// copied to the log or to a note unless it is a well formed version or a number.
/// </summary>
public sealed class UpdateWatch(IAgentStateStore store, TimeProvider time, string currentVersion, string os, string architecture,
    TimeSpan interval, Action<string> log)
{
    public const string NoteKey = "updateAvailable";
    private const string ProtocolNote = "protocolUnsupported";

    private long? _lookedAt;

    private sealed record Notice(string Version, string Current, string LoggedOn);

    private sealed record Answer(AgentReleaseCatalog? Catalog, bool SessionRefused = false);

    /// <summary>One look at the catalogue. A failure only goes to the log.</summary>
    public Task CheckAsync(IAgentReleaseClient releases, CancellationToken ct) => LookAsync(releases, ct);

    /// <summary>Looks when it starts and every interval, until cancelled. It never throws.</summary>
    public async Task WatchAsync(IAgentReleaseClient releases, CancellationToken ct)
    {
        try
        {
            await DropOutdatedAsync(ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                var wait = _lookedAt is { } last ? interval - time.GetElapsedTime(last) : TimeSpan.Zero;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, time, ct).ConfigureAwait(false);
                await LookAsync(releases, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            log($"No se vigilan las versiones nuevas: {e.GetType().Name}.");
        }
    }

    /// <summary>
    /// The protocol of this agent was refused: only the catalogue is asked, every interval. Null when it is worth connecting again, when
    /// the device is not linked as it was, or when the process stops.
    /// </summary>
    public async Task<PollResult?> AwaitSupportAsync(
        IAgentReleaseClient releases, Func<CancellationToken, Task<bool>> sameLink, TimeSpan linkPoll, CancellationToken ct)
    {
        try
        {
            // What this first look admits is not believed: the server has just refused.
            var answer = await LookAsync(releases, ct).ConfigureAwait(false);
            while (!answer.SessionRefused)
            {
                await NoteRefusalAsync(answer.Catalog?.Protocol, ct).ConfigureAwait(false);
                var from = time.GetTimestamp();
                for (var left = interval; left > TimeSpan.Zero; left = interval - time.GetElapsedTime(from))
                {
                    await Task.Delay(left < linkPoll ? left : linkPoll, time, ct).ConfigureAwait(false);
                    if (!await sameLink(ct).ConfigureAwait(false))
                        return null;
                }

                answer = await LookAsync(releases, ct).ConfigureAwait(false);

                // A catalogue without a manifest does not tell: connecting again is the only way to know.
                if (answer.Catalog is { } catalog && (catalog.Protocol is not { } protocol
                    || (protocol.Minimum <= DeviceCloudChannel.ProtocolVersion && DeviceCloudChannel.ProtocolVersion <= protocol.Current)))
                    return null;
            }

            return PollResult.RelinkRequired;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<Answer> LookAsync(IAgentReleaseClient releases, CancellationToken ct)
    {
        Answer answer;
        try
        {
            answer = new Answer(await releases.GetCatalogAsync(ct).ConfigureAwait(false));
            // Only a version that can be installed here.
            var mine = answer.Catalog!.Packages?.Any(p => p.Os == os && p.Arch == architecture) == true;
            await NoteVersionAsync(mine ? answer.Catalog.Version : null, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The message of an error may carry what the server sent.
            log($"No se ha podido consultar si hay una versión nueva: {e.GetType().Name}.");
            answer = new Answer(null, e is ProtocolException p && (p.Code == "invalid_grant" || p.Status == HttpStatusCode.Unauthorized));
        }

        _lookedAt = time.GetTimestamp();
        return answer;
    }

    private async Task NoteVersionAsync(string? version, CancellationToken ct)
    {
        if (!ReleaseVersion.IsNewer(version, currentVersion))
        {
            await store.RemoveStatusNoteAsync(NoteKey, ct).ConfigureAwait(false);
            return;
        }

        var now = time.GetUtcNow();
        var today = now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var said = Read(await FindAsync(NoteKey, ct).ConfigureAwait(false));
        if (said?.LoggedOn != today)
            log($"Hay una versión nueva ({version}): descárgala desde la PWA (Dispositivos → Instalar el agente).");
        var json = JsonSerializer.Serialize(new Notice(version!, currentVersion, today), ProtocolJson.Options);
        await store.SaveStatusNoteAsync(new StatusNote(NoteKey, StatusSeverity.Info, json, now), ct).ConfigureAwait(false);
    }

    // After an update the note is stale even if the server cannot be asked.
    private async Task DropOutdatedAsync(CancellationToken ct)
    {
        if (await FindAsync(NoteKey, ct).ConfigureAwait(false) is { } note && !ReleaseVersion.IsNewer(Read(note)?.Version, currentVersion))
            await store.RemoveStatusNoteAsync(NoteKey, ct).ConfigureAwait(false);
    }

    // The poller writes this note; a launch that is refused does not.
    private async Task NoteRefusalAsync(AgentReleaseProtocolDto? protocol, CancellationToken ct)
    {
        var note = await FindAsync(ProtocolNote, ct).ConfigureAwait(false);
        if (note is not null && (note.Json != "{}" || protocol is null))
            return;
        var json = protocol is null
            ? "{}"
            : JsonSerializer.Serialize(
                new ProtocolUnsupportedProblem(ProtocolErrorCodes.ProtocolUnsupported, protocol.Minimum, protocol.Current), ProtocolJson.Options);
        await store.SaveStatusNoteAsync(new StatusNote(ProtocolNote, StatusSeverity.Error, json, time.GetUtcNow()), ct).ConfigureAwait(false);
    }

    private async Task<StatusNote?> FindAsync(string key, CancellationToken ct) =>
        (await store.GetStatusNotesAsync(ct).ConfigureAwait(false)).FirstOrDefault(n => n.Key == key);

    private static Notice? Read(StatusNote? note)
    {
        try
        {
            return note is null ? null : JsonSerializer.Deserialize<Notice>(note.Json, ProtocolJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

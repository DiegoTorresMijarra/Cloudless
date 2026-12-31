using DeviceCloud.Agent.Pc.Core.Commands;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Core.Updates;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>
/// The background process (ADR-0031): the only one that writes the state and uses the credential. It opens no port; the CLI talks to it
/// through the state database.
/// </summary>
public sealed class BackgroundAgent(BackgroundAgentServices services, BackgroundAgentOptions options)
{
    private const string RelinkKey = "relinkRequired";
    private const string CaKey = "caCertificate";
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);

    public async Task<BackgroundExit> RunAsync(CancellationToken shutdown)
    {
        // The end of the host and the "stop" command stop the agent in the same way.
        using var asked = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        _asked = asked;
        var stopping = asked.Token;
        try
        {
            if (await AgentStartupChecks.RefusalAsync(services, options, Log, stopping) is { } refusal)
            {
                Log(refusal);
                return BackgroundExit.Refused;
            }

            await using var instance = await AcquireAsync(stopping);
            _since = services.Time.GetUtcNow();
            services.Started?.Invoke();
            await using var state = await services.OpenState(stopping);
            services.Environment.EnterLowPriority();

            using var hard = new CancellationTokenSource(Timeout.InfiniteTimeSpan, services.Time);
            await using var cut = stopping.Register(() => hard.CancelAfter(options.StopTimeout));
            await ServeAsync(state, hard.Token, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }

        return BackgroundExit.Stopped;
    }

    private CancellationTokenSource? _asked;
    private DateTimeOffset _since;

    private void Log(string line) => services.Log(SecretRedactor.Redact(line));

    private async Task<IAsyncDisposable> AcquireAsync(CancellationToken stopping)
    {
        var told = false;
        while (true)
        {
            if (await services.Environment.TryAcquireInstanceLockAsync(stopping) is { } held)
                return held;
            if (!told)
                Log("Hay otra instancia del agente en marcha; se espera a que termine.");
            told = true;
            await Task.Delay(options.InstanceLockPollInterval, services.Time, stopping);
        }
    }

    // Shared by the scheduled copies and the restores in place: a Job is never copied while its folder is being restored.
    private readonly JobRunGate _gate = new();

    // One connection after another: a new one when the device is linked again, or after an unexpected failure. The queue of commands is
    // served all along, also without a connection.
    private async Task ServeAsync(IAgentStateStore state, CancellationToken hard, CancellationToken stopping)
    {
        using var commands = new CommandQueue(state, services.Time, Log);
        using var wake = new SemaphoreSlim(0);
        // They outlive the connections: what a watcher has seen stays good when the device connects again.
        using var watches = services.ChangeWatcher is { } watcher ? new SourceWatches(watcher, services.Time) : null;
        using var over = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var listening = ListenAsync(state, commands, wake, over.Token);
        try
        {
            string? dead = null;
            var pause = options.RetryPause;
            var told = false;
            var updates = new UpdateWatch(
                state, services.Time, options.Version, options.Platform, options.Architecture, options.UpdateCheckInterval, Log);
            while (!stopping.IsCancellationRequested)
            {
                try
                {
                    var credential = await services.Credentials.LoadAsync(stopping);
                    if (credential is null || credential.MachineId != services.Environment.MachineId || credential.RefreshToken == dead)
                    {
                        if (!told)
                            await AskToLinkAsync(state, stopping);
                        told = true;
                        await wake.WaitAsync(options.Scheduler.TickInterval, stopping);
                        continue;
                    }

                    told = false;
                    var sink = new CredentialStoreSink(services.Credentials, services.Environment.MachineId);
                    var gaveUp = await ConnectAsync(state, updates, credential, sink, commands, watches, wake, hard, stopping);
                    // The dead one is the last one that was used, not the one there is now: it may already be a new one.
                    if (gaveUp is PollResult.RelinkRequired or PollResult.ProtocolUnsupported)
                        dead = sink.LastToken ?? credential.RefreshToken;
                    pause = options.RetryPause;
                }
                // A failure that is not the cancellation itself may arrive once the stop was asked: noted, and the loop ends.
                catch (Exception e) when (e is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    if (stopping.IsCancellationRequested)
                    {
                        Log($"Error inesperado al detener el agente: {e}");
                        break;
                    }

                    Log($"Error inesperado; se reintenta en {pause.TotalSeconds:0} s: {e}");
                    await Task.Delay(pause, services.Time, stopping);
                    pause = pause * 2 < LongestPause ? pause * 2 : LongestPause;
                }
            }
        }
        finally
        {
            await over.CancelAsync();
            await listening;
        }
    }

    private async Task AskToLinkAsync(IAgentStateStore state, CancellationToken ct)
    {
        Log("No hay una credencial válida de este equipo: hay que volver a vincularlo.");
        await state.SetConfigAsync(new Dictionary<string, string?> { [AgentConfigKeys.CredentialState] = "RelinkRequired" }, ct);
        await state.SaveStatusNoteAsync(new StatusNote(RelinkKey, StatusSeverity.Error, "{}", services.Time.GetUtcNow()), ct);
    }

    // Returns why the scheduler gave up, or null when the credential changed or the process stops.
    private async Task<PollResult?> ConnectAsync(
        IAgentStateStore state, UpdateWatch updates, StoredCredential credential, CredentialStoreSink sink, CommandQueue commands,
        SourceWatches? watches, SemaphoreSlim wake, CancellationToken hard, CancellationToken stopping)
    {
        await DeviceAdoption.ForgetOtherDeviceAsync(state, credential.DeviceId, Log, stopping);
        await state.SetConfigAsync(new Dictionary<string, string?>
        {
            [AgentConfigKeys.DeviceId] = credential.DeviceId.ToString(),
            [AgentConfigKeys.ServerUrls] = JsonSerializer.Serialize(credential.ServerUrls, ProtocolJson.Options),
            [AgentConfigKeys.CredentialState] = null,
        }, stopping);
        await state.RemoveStatusNoteAsync(RelinkKey, stopping);

        using var root = await NotedExtraRootAsync(state, credential, stopping);
        using var channel = new DeviceCloudChannel(
            new DeviceCloudClientOptions(
                [.. credential.ServerUrls.Select(u => new Uri(u))], options.Product, options.Version, options.Platform, options.Architecture,
                root),
            sink, services.Time, Log);
        var client = new BackupProtocolClient(channel);
        var executor = new RunExecutor(
            client, new TusUploader(channel), state, services.Files, services.Environment, services.Conditions,
            new BandwidthLimiter(null, services.Time), services.Time, options.Run, Log, watches);
        var launcher = new JobLauncher(
            client, executor, state, services.Time, commands.SettleBeforeLaunchAsync, commands.EndedAsync, hard, stopping);
        var scheduler = new JobScheduler(
            new JobsPoller(client, state, services.Time, options.Scheduler, Log), state, services.Conditions, launcher, _gate,
            services.Time, options.Scheduler);

        await commands.AttachAsync(scheduler, launcher, client);
        using var over = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var releases = new AgentReleaseClient(channel);
        var watching = updates.WatchAsync(releases, over.Token);
        // Apart from the scheduler: a Run in course does not delay what the command line asks for.
        var refreshing = RefreshOnDemandAsync(
            state, new JobsPoller(client, state, services.Time, options.Scheduler, Log), wake, over.Token);
        var restoring = new RestoreQueue(state, services, options, _gate, Log)
            .ServeAsync(new RestoreClient(channel), client, over.Token);
        try
        {
            while (!stopping.IsCancellationRequested && scheduler.StoppedBy is null)
            {
                var current = await services.Credentials.LoadAsync(stopping);
                // A link from the command line, also of the same device, changes the URLs, the CA or the token.
                if (current?.DeviceId != credential.DeviceId || current.MachineId != credential.MachineId
                    || current.CaCertificateSha256 != credential.CaCertificateSha256
                    || !current.ServerUrls.SequenceEqual(credential.ServerUrls)
                    || current.RefreshToken != (sink.LastToken ?? credential.RefreshToken))
                    break;
                watches?.Sync([.. (await state.GetJobCopiesAsync(stopping)).Select(DueJobQueue.Read)]);
                var ran = await scheduler.TickAsync(stopping);
                await NoteUnreadableSchedulesAsync(state, stopping);
                if (!ran)
                    await wake.WaitAsync(options.Scheduler.TickInterval, stopping);
            }
        }
        finally
        {
            await over.CancelAsync();
            await watching;
            await refreshing;
            await restoring;
            // Before the channel is disposed: nothing else may use it.
            await commands.DetachAsync();
        }

        if (scheduler.StoppedBy is not PollResult.ProtocolUnsupported)
            return scheduler.StoppedBy;

        // Nothing is synchronised any more; the catalogue tells when the server takes this protocol again.
        return await updates.AwaitSupportAsync(releases, async ct =>
        {
            var current = await services.Credentials.LoadAsync(ct);
            return current?.DeviceId == credential.DeviceId && current.MachineId == credential.MachineId
                && current.ServerUrls.SequenceEqual(credential.ServerUrls);
        }, options.Scheduler.TickInterval, stopping);
    }

    private async Task RefreshOnDemandAsync(
        IAgentStateStore state, JobsPoller poller, SemaphoreSlim wake, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var asked = (await state.GetCommandsAsync(LocalCommandState.Queued, ct))
                        .Where(c => c.Kind == LocalCommandKind.Refresh)
                        .ToList();
                    if (asked.Count > 0)
                    {
                        var result = await PollWithinAsync(poller, ct);
                        var done = result is PollResult.Updated or PollResult.NotModified
                            ? LocalCommandState.Succeeded
                            : LocalCommandState.Failed;
                        foreach (var command in asked)
                            await state.UpdateCommandAsync(command with { State = done, UpdatedAt = services.Time.GetUtcNow() }, ct);
                        if (wake.CurrentCount == 0)
                            wake.Release();
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Log($"No se pudieron pedir los Jobs: {e.GetType().Name}");
                }

                await Task.Delay(options.CommandPollInterval, services.Time, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    // The channel keeps retrying an unreachable server: the command line does not wait that long.
    private static async Task<PollResult> PollWithinAsync(JobsPoller poller, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            return await poller.PollAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return PollResult.Unavailable;
        }
    }

    private async Task ListenAsync(IAgentStateStore state, CommandQueue commands, SemaphoreSlim wake, CancellationToken ct)
    {
        using var signal = new SemaphoreSlim(0);
        // The signal only brings the reading forward; the poll finds the commands without it.
        using var watcher = services.WatchCommands?.Invoke(() =>
        {
            try
            {
                signal.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        });
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var changed = await commands.PickUpAsync(ct);
                changed |= await HandleOfflineAsync(state, ct);
                if (changed && wake.CurrentCount == 0)
                    wake.Release();
                await signal.WaitAsync(options.CommandPollInterval, ct);
                while (signal.Wait(0, ct))
                {
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                Log($"No se pudieron leer las órdenes: {e}");
                await Task.Delay(options.CommandPollInterval, services.Time, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    // The commands that need no connection, each carried out by its handler.
    private async Task<bool> HandleOfflineAsync(IAgentStateStore state, CancellationToken ct)
    {
        var waiting = (await state.GetCommandsAsync(LocalCommandState.Queued, ct))
            .Concat(await state.GetCommandsAsync(LocalCommandState.Running, ct))
            .OrderBy(c => c.CreatedAt)
            .ToList();
        var changed = false;
        var stop = false;
        foreach (var command in waiting)
        {
            if (services.CommandHandlers.FirstOrDefault(h => h.Kind == command.Kind) is { } handler)
                await handler.HandleAsync(command, ct);
            else if (command.Kind == LocalCommandKind.Link)
                // The command line links by itself: the code never reaches this process. This only says there is one, and wakes it.
                await state.UpdateCommandAsync(command with { State = LocalCommandState.Succeeded, UpdatedAt = services.Time.GetUtcNow() }, ct);
            else if (command.Kind == LocalCommandKind.Stop)
            {
                // One asked before this process had the lock was meant for an earlier one.
                var mine = command.CreatedAt >= _since;
                stop |= mine;
                await state.UpdateCommandAsync(command with
                {
                    State = mine ? LocalCommandState.Succeeded : LocalCommandState.Cancelled,
                    UpdatedAt = services.Time.GetUtcNow(),
                }, ct);
            }
            else
                continue;
            changed |= (await state.GetCommandAsync(command.Id, ct))?.State != command.State;
        }

        if (stop)
            await _asked!.CancelAsync();
        return changed;
    }

    private async Task NoteUnreadableSchedulesAsync(IAgentStateStore state, CancellationToken ct)
    {
        var evaluator = new ScheduleEvaluator(options.Scheduler);
        var notes = (await state.GetStatusNotesAsync(ct)).Select(n => n.Key).ToHashSet();
        foreach (var copy in await state.GetJobCopiesAsync(ct))
        {
            var job = DueJobQueue.Read(copy);
            var key = $"unreadableSchedule:{job.Id}";
            var unreadable = job.Enabled && evaluator.NextScheduledAt(job.Schedule, services.Time.GetUtcNow()) is null;
            if (unreadable && !notes.Contains(key))
                await state.SaveStatusNoteAsync(new StatusNote(key, StatusSeverity.Warning,
                    JsonSerializer.Serialize(new { jobId = job.Id, job = job.Name }, ProtocolJson.Options), services.Time.GetUtcNow()), ct);
            else if (!unreadable && notes.Contains(key))
                await state.RemoveStatusNoteAsync(key, ct);
        }
    }

    // The failure is retried with longer pauses, so the user has to be able to see it.
    private async Task<X509Certificate2?> NotedExtraRootAsync(IAgentStateStore state, StoredCredential credential, CancellationToken ct)
    {
        try
        {
            var root = await ExtraRootAsync(credential, ct);
            await state.RemoveStatusNoteAsync(CaKey, ct);
            return root;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Also with the stop asked: the note says why there is no connection.
            await state.SaveStatusNoteAsync(
                new StatusNote(CaKey, StatusSeverity.Error, "{}", services.Time.GetUtcNow()), CancellationToken.None);
            throw;
        }
    }

    // The server's own authority, kept next to the credential and pinned by its hash.
    private async Task<X509Certificate2?> ExtraRootAsync(StoredCredential credential, CancellationToken ct)
    {
        if (credential.CaCertificateSha256 is not { } expected)
            return null;
        if (services.ReadServerCa is not { } read)
            throw new InvalidOperationException("No se puede leer el certificado ca.pem.");
        var certificate = X509Certificate2.CreateFromPem(await read(ct));
        if (string.Equals(Convert.ToHexString(SHA256.HashData(certificate.RawData)), expected.Replace(":", ""), StringComparison.OrdinalIgnoreCase))
            return certificate;
        certificate.Dispose();
        throw new InvalidOperationException("El certificado ca.pem no es el que se aceptó al vincular el equipo.");
    }
}

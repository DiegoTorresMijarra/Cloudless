using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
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
    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);

    public async Task<BackgroundExit> RunAsync(CancellationToken stopping)
    {
        try
        {
            if (await RefusalAsync(stopping) is { } refusal)
            {
                Log(refusal);
                return BackgroundExit.Refused;
            }

            await using var instance = await AcquireAsync(stopping);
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

    private void Log(string line) => services.Log(SecretRedactor.Redact(line));

    /// <summary>The startup checks of agente-pc.md 3.1: nothing is written and nothing is sent when one fails.</summary>
    private async Task<string?> RefusalAsync(CancellationToken ct)
    {
        if (services.Environment.IsPrivilegedUser && !options.AllowPrivileged)
            return "El agente no se ejecuta como administrador (root o SYSTEM). Si es lo que quieres, usa --allow-privileged.";

        foreach (var folder in (ICredentialStore[])[services.Credentials, services.StateFolder])
        {
            var health = await folder.CheckAsync(ct);
            if (health.Status == CredentialStoreStatus.Secure)
                continue;
            // A second look tells whether the first one could repair it.
            var again = await folder.CheckAsync(ct);
            if (again.Status != CredentialStoreStatus.Secure)
                return $"Carpeta del agente insegura y no se puede corregir ({again.Issue}): {again.Path}";
            Log($"Se han corregido los permisos de una carpeta del agente ({health.Issue}): {health.Path}");
        }

        foreach (var folder in (LocalPath[])[services.Environment.Paths.State, services.Environment.Paths.Config])
        {
            if ((await VolumeOfNearestAsync(folder, ct)).IsNetwork)
                return $"La carpeta del agente está en una unidad de red, que no se admite: {folder}";
        }

        return null;
    }

    // The folders of the agent may not have been created yet: the volume is that of the nearest one that exists.
    private async Task<VolumeInfo> VolumeOfNearestAsync(LocalPath folder, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                return await services.VolumeOf(folder, ct);
            }
            catch (IOException) when (folder.Parent is { } parent)
            {
                folder = parent;
            }
        }
    }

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

    // One connection after another: a new one when the device is linked again, or after an unexpected failure.
    private async Task ServeAsync(IAgentStateStore state, CancellationToken hard, CancellationToken stopping)
    {
        string? dead = null;
        var pause = FirstPause;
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
                    await Task.Delay(options.Scheduler.TickInterval, services.Time, stopping);
                    continue;
                }

                told = false;
                if (await ConnectAsync(state, updates, credential, hard, stopping) is PollResult.RelinkRequired or PollResult.ProtocolUnsupported)
                    dead = (await services.Credentials.LoadAsync(stopping))?.RefreshToken ?? credential.RefreshToken;
                pause = FirstPause;
            }
            catch (Exception e) when (!stopping.IsCancellationRequested)
            {
                Log($"Error inesperado; se reintenta en {pause.TotalSeconds:0} s: {e}");
                await Task.Delay(pause, services.Time, stopping);
                pause = pause * 2 < LongestPause ? pause * 2 : LongestPause;
            }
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
        IAgentStateStore state, UpdateWatch updates, StoredCredential credential, CancellationToken hard, CancellationToken stopping)
    {
        await state.SetConfigAsync(new Dictionary<string, string?>
        {
            [AgentConfigKeys.DeviceId] = credential.DeviceId.ToString(),
            [AgentConfigKeys.ServerUrls] = JsonSerializer.Serialize(credential.ServerUrls, ProtocolJson.Options),
            [AgentConfigKeys.CredentialState] = null,
        }, stopping);
        await state.RemoveStatusNoteAsync(RelinkKey, stopping);

        using var root = await ExtraRootAsync(credential, stopping);
        using var channel = new DeviceCloudChannel(
            new DeviceCloudClientOptions(
                [.. credential.ServerUrls.Select(u => new Uri(u))], options.Product, options.Version, options.Platform, options.Architecture,
                root),
            new CredentialStoreSink(services.Credentials, services.Environment.MachineId), services.Time, Log);
        var client = new BackupProtocolClient(channel);
        var executor = new RunExecutor(
            client, new TusUploader(channel), state, services.Files, services.Environment, services.Conditions,
            new BandwidthLimiter(null, services.Time), services.Time, options.Run, Log);
        using var commands = new CommandQueue(state, services.Time, Log);
        var launcher = new JobLauncher(client, executor, state, services.Time, commands.EndedAsync, hard, stopping);
        var scheduler = new JobScheduler(
            new JobsPoller(client, state, services.Time, options.Scheduler, Log), state, services.Conditions, launcher, new JobRunGate(),
            services.Time, options.Scheduler);

        using var wake = new SemaphoreSlim(0);
        using var over = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var listening = ListenAsync(commands, scheduler, launcher, wake, over.Token);
        var releases = new AgentReleaseClient(channel);
        var watching = updates.WatchAsync(releases, over.Token);
        try
        {
            while (!stopping.IsCancellationRequested && scheduler.StoppedBy is null)
            {
                var current = await services.Credentials.LoadAsync(stopping);
                if (current?.DeviceId != credential.DeviceId || current.MachineId != credential.MachineId)
                    break;
                var ran = await scheduler.TickAsync(stopping);
                await NoteUnreadableSchedulesAsync(state, stopping);
                if (!ran)
                    await wake.WaitAsync(options.Scheduler.TickInterval, stopping);
            }
        }
        finally
        {
            await over.CancelAsync();
            await listening;
            await watching;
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

    private async Task ListenAsync(
        CommandQueue commands, JobScheduler scheduler, JobLauncher launcher, SemaphoreSlim wake, CancellationToken ct)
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
                await commands.PickUpAsync(scheduler, launcher, ct);
                if (wake.CurrentCount == 0)
                    wake.Release();
                await signal.WaitAsync(options.CommandPollInterval, ct);
                // Wake the scheduler only when something was signalled or waits.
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

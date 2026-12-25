using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>
/// The commands of the CLI that need the server (agente-pc.md 8.2). What has been done is derived from the runs: after a restart, a
/// command left running is not executed again for a job whose run started after it was asked for and has finished. Without a connection
/// they wait queued.
/// </summary>
internal sealed class CommandQueue(IAgentStateStore state, TimeProvider time, Action<string> log) : IDisposable
{
    private const string CancelledCode = "cancelled";
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Dictionary<Guid, Active> _active = [];
    private Connection? _connection;

    private sealed record Active(DateTimeOffset AskedAt, Dictionary<Guid, JobResult?> Jobs);

    private sealed record Connection(JobScheduler Scheduler, JobLauncher Launcher, IBackupProtocolClient Client);

    public async Task AttachAsync(JobScheduler scheduler, JobLauncher launcher, IBackupProtocolClient client)
    {
        await _turn.WaitAsync(CancellationToken.None);
        _connection = new Connection(scheduler, launcher, client);
        _turn.Release();
    }

    /// <summary>The commands in course stay running: the next connection takes them again.</summary>
    public async Task DetachAsync()
    {
        await _turn.WaitAsync(CancellationToken.None);
        _connection = null;
        _active.Clear();
        _turn.Release();
    }

    /// <summary>Takes the new commands and applies the cancellations; true when something changed.</summary>
    public async Task<bool> PickUpAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (_connection is not { } connection)
                return false;

            var changed = false;
            foreach (var (id, active) in _active.ToList())
            {
                if ((await state.GetCommandAsync(id, ct))?.State != LocalCommandState.Cancelled)
                    continue;
                _active.Remove(id);
                foreach (var (jobId, result) in active.Jobs)
                {
                    if (result is null && !IsWanted(jobId))
                        connection.Scheduler.CancelRequest(jobId);
                }

                log($"Orden {id} cancelada.");
                changed = true;
            }

            changed |= await CloseGoneJobsAsync(connection, ct);

            var waiting = (await state.GetCommandsAsync(LocalCommandState.Queued, ct))
                .Concat(await state.GetCommandsAsync(LocalCommandState.Running, ct))
                .Where(c => c.Kind == LocalCommandKind.RunNow && !_active.ContainsKey(c.Id))
                .OrderBy(c => c.CreatedAt)
                .ToList();
            foreach (var command in waiting)
                changed |= await StartAsync(command, connection.Scheduler, ct);

            foreach (var command in await state.GetCommandsAsync(LocalCommandState.Cancelled, ct))
                changed |= await SettleAsync(command, connection, null, ct) == Settlement.Done;

            return changed;
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>
    /// Closes, before a job is launched, what a cancelled command left open in it. It throws while the
    /// server cannot be told, so that the run is not resumed.
    /// </summary>
    public async Task SettleBeforeLaunchAsync(Guid jobId, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (_connection is not { } connection)
                return;
            foreach (var command in await state.GetCommandsAsync(LocalCommandState.Cancelled, ct))
            {
                if (await SettleAsync(command, connection, jobId, ct) == Settlement.Pending)
                    throw new HttpRequestException("A cancelled run could not be closed yet.");
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    public async Task EndedAsync(JobResult result)
    {
        await _turn.WaitAsync(CancellationToken.None);
        try
        {
            var counted = false;
            foreach (var (id, active) in _active.ToList())
            {
                // A run that had started before the command was asked for does not satisfy it.
                if (!active.Jobs.ContainsKey(result.JobId) || result.StartedAt < active.AskedAt)
                    continue;
                active.Jobs[result.JobId] = result;
                counted = true;
                await CloseIfDoneAsync(id, active, CancellationToken.None);
            }

            // So that a refused job is not launched again later on its own.
            if (counted && !IsWanted(result.JobId))
                _connection?.Scheduler.CancelRequest(result.JobId);
        }
        finally
        {
            _turn.Release();
        }
    }

    private bool IsWanted(Guid jobId) => _active.Values.Any(a => a.Jobs.TryGetValue(jobId, out var result) && result is null);

    private static string JobsKey(Guid commandId) => $"commandJobs:{commandId}";

    private Task ForgetJobsAsync(Guid commandId, CancellationToken ct) =>
        state.SetConfigAsync(new Dictionary<string, string?> { [JobsKey(commandId)] = null }, ct);

    private async Task<bool> CloseGoneJobsAsync(Connection connection, CancellationToken ct)
    {
        if (_active.Count == 0)
            return false;

        var jobs = (await state.GetJobCopiesAsync(ct)).Select(DueJobQueue.Read).ToDictionary(j => j.Id);
        var changed = false;
        foreach (var (id, active) in _active.ToList())
        {
            var gone = active.Jobs
                .Where(j => j.Value is null && !(jobs.TryGetValue(j.Key, out var job) && job.Enabled))
                .Select(j => j.Key)
                .ToList();
            foreach (var jobId in gone)
            {
                var code = jobs.ContainsKey(jobId) ? ProtocolErrorCodes.JobDisabled : ProtocolErrorCodes.JobNotFound;
                active.Jobs[jobId] = new JobResult(jobId, RunStatus.Rejected, code, time.GetUtcNow(), null);
                connection.Scheduler.CancelRequest(jobId);
                changed = true;
            }

            if (gone.Count > 0)
                await CloseIfDoneAsync(id, active, ct);
        }

        return changed;
    }

    private enum Settlement
    {
        Nothing,
        Done,
        Pending,
    }

    /// <summary>
    /// Stops the runs that a cancelled command started and closes them as cancelled, here and in the server. What it asked for is kept
    /// until then, also across restarts. The stop of the process is not a cancellation: those runs stay resumable.
    /// </summary>
    private async Task<Settlement> SettleAsync(LocalCommand command, Connection connection, Guid? only, CancellationToken ct)
    {
        if (await state.GetConfigAsync(JobsKey(command.Id), ct) is not { } json)
            return Settlement.Nothing;
        var jobs = JsonSerializer.Deserialize<List<Guid>>(json) ?? [];
        var unfinished = await state.GetUnfinishedRunsAsync(ct);
        var outcome = Settlement.Nothing;
        var waiting = false;
        foreach (var jobId in jobs.Where(j => (only is null || j == only) && !IsWanted(j)))
        {
            if (connection.Launcher.StartedAt(jobId) is { } startedAt)
            {
                if (startedAt >= command.CreatedAt)
                {
                    connection.Launcher.Cancel(jobId);
                    waiting = true;
                }

                continue;
            }

            foreach (var run in unfinished.Where(r => r.JobId == jobId && r.StartedAt >= command.CreatedAt))
            {
                if (run.ServerRunId is { } serverId && !await CancelInServerAsync(connection.Client, serverId, ct))
                    return Settlement.Pending;
                await state.SaveRunAsync(
                    run with { Phase = LocalRunPhase.Cancelled, FinishedAt = time.GetUtcNow(), EndReason = CancelledCode }, ct);
                await state.ReplacePendingPlanAsync(jobId, [], ct);
                outcome = Settlement.Done;
            }
        }

        if (only is null && !waiting)
        {
            await ForgetJobsAsync(command.Id, ct);
            outcome = Settlement.Done;
        }

        return outcome;
    }

    private async Task<bool> CancelInServerAsync(IBackupProtocolClient client, Guid runId, CancellationToken ct)
    {
        try
        {
            await client.CancelAsync(runId, new CancelRunRequest(false, null), ct);
            return true;
        }
        catch (ProtocolException e) when ((int)e.Status is >= 400 and < 500 and not 401 and not 429)
        {
            // It is not there any more, or it had already ended.
            return true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log($"No se pudo cancelar la Ejecución {runId}; se reintentará: {e.Message}");
            return false;
        }
    }

    private async Task<bool> StartAsync(LocalCommand command, JobScheduler scheduler, CancellationToken ct)
    {
        // Before the copies: both are saved at once, and an answer that arrives between the two reads must not look like one without jobs.
        var answered = await state.GetConfigAsync(AgentConfigKeys.JobsETag, ct) is not null;
        var copies = await state.GetJobCopiesAsync(ct);
        // Without a copy of the jobs yet, the command waits for the first answer of the server.
        if (copies.Count == 0 && command.State == LocalCommandState.Queued && !answered)
            return false;

        string? name;
        try
        {
            name = JsonSerializer.Deserialize<RunNowArgs>(command.ArgsJson, ProtocolJson.Options)?.Job;
        }
        catch (JsonException e)
        {
            log($"Orden {command.Id} ilegible: {e.Message}");
            await FailAsync(command, ProtocolErrorCodes.JobNotFound, ct);
            return true;
        }

        var jobs = copies.Select(DueJobQueue.Read)
            .Where(j => name is null
                ? j.Enabled
                : string.Equals(j.Name, name, StringComparison.OrdinalIgnoreCase) || (Guid.TryParse(name, out var id) && j.Id == id))
            .ToList();
        // The server has answered and there is nothing to run: the command would never end.
        if (name is null && copies.Count == 0)
        {
            await FailAsync(command, ProtocolErrorCodes.JobNotFound, ct);
            return true;
        }

        if (name is not null && !jobs.Exists(j => j.Enabled))
        {
            await FailAsync(command, jobs.Count == 0 ? ProtocolErrorCodes.JobNotFound : ProtocolErrorCodes.JobDisabled, ct);
            return true;
        }

        var enabled = jobs.Where(j => j.Enabled).ToList();
        await state.SetConfigAsync(
            new Dictionary<string, string?> { [JobsKey(command.Id)] = JsonSerializer.Serialize(enabled.Select(j => j.Id)) }, ct);
        if (command.State == LocalCommandState.Queued
            && !await state.UpdateCommandAsync(command with { State = LocalCommandState.Running, UpdatedAt = time.GetUtcNow() }, ct))
        {
            await ForgetJobsAsync(command.Id, ct);
            return true;
        }

        log($"Orden {command.Id} en curso.");

        var active = new Active(command.CreatedAt, []);
        foreach (var job in enabled)
        {
            var result = Finished(await state.GetLatestRunAsync(job.Id, ct), command.CreatedAt);
            active.Jobs[job.Id] = result;
            if (result is null)
                scheduler.RequestRun(job.Id);
        }

        _active[command.Id] = active;
        await CloseIfDoneAsync(command.Id, active, ct);
        return true;
    }

    // The result that the latest run gives to a command asked for before it, if it has one.
    private static JobResult? Finished(LocalRun? run, DateTimeOffset askedAt) =>
        run is not { FinishedAt: not null } || run.StartedAt < askedAt
        // Those are followed by another run that takes their place.
        || run.EndReason is "superseded" or "interrupted" or "plan_outdated"
            ? null
            : run.Phase switch
            {
                LocalRunPhase.Done => new JobResult(run.JobId, RunStatus.Completed, null, run.StartedAt, run.Id),
                LocalRunPhase.Cancelled => new JobResult(run.JobId, RunStatus.RunEnded, run.EndReason, run.StartedAt, run.Id),
                _ => new JobResult(run.JobId, RunStatus.Failed, run.EndReason, run.StartedAt, run.Id),
            };

    private async Task CloseIfDoneAsync(Guid id, Active active, CancellationToken ct)
    {
        if (active.Jobs.Values.Any(r => r is null))
            return;
        _active.Remove(id);
        if (await state.GetCommandAsync(id, ct) is not { } command || command.State == LocalCommandState.Cancelled)
            return;
        var results = active.Jobs.Values.Select(r => new { r!.JobId, status = r.Status.ToString(), r.Code, localRunId = r.LocalRunId }).ToList();
        var failed = active.Jobs.Values.Any(r => r!.Status != RunStatus.Completed);
        var closed = await state.UpdateCommandAsync(command with
        {
            State = failed ? LocalCommandState.Failed : LocalCommandState.Succeeded,
            // A single refusal is also the code of the command, as when it is refused before it starts.
            ResultJson = JsonSerializer.Serialize(
                new { code = results is [{ status: nameof(RunStatus.Rejected) } only] ? only.Code : null, runs = results },
                ProtocolJson.Options),
            UpdatedAt = time.GetUtcNow(),
        }, ct);
        if (closed)
            await ForgetJobsAsync(id, ct);
    }

    private async Task FailAsync(LocalCommand command, string code, CancellationToken ct)
    {
        if (await state.UpdateCommandAsync(command with
        {
            State = LocalCommandState.Failed,
            ResultJson = JsonSerializer.Serialize(new { code }, ProtocolJson.Options),
            UpdatedAt = time.GetUtcNow(),
        }, ct))
            await ForgetJobsAsync(command.Id, ct);
    }

    public void Dispose() => _turn.Dispose();
}

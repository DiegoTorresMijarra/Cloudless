using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>
/// The commands of the CLI (agente-pc.md 8.2). What has been done is derived from the runs: after a restart, a command left running is
/// not executed again for a job whose run started after it was asked for and has finished.
/// </summary>
internal sealed class CommandQueue(IAgentStateStore state, TimeProvider time, Action<string> log) : IDisposable
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Dictionary<Guid, Active> _active = [];

    private sealed record Active(Dictionary<Guid, JobResult?> Jobs);

    /// <summary>Takes the new commands and applies the cancellations.</summary>
    public async Task PickUpAsync(JobScheduler scheduler, JobLauncher launcher, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            foreach (var (id, active) in _active.ToList())
            {
                if ((await state.GetCommandAsync(id, ct))?.State != LocalCommandState.Cancelled)
                    continue;
                foreach (var (jobId, result) in active.Jobs)
                {
                    if (result is not null)
                        continue;
                    scheduler.CancelRequest(jobId);
                    launcher.Cancel(jobId);
                }

                _active.Remove(id);
                log($"Orden {id} cancelada.");
            }

            var waiting = (await state.GetCommandsAsync(LocalCommandState.Queued, ct))
                .Concat(await state.GetCommandsAsync(LocalCommandState.Running, ct))
                .Where(c => c.Kind == LocalCommandKind.RunNow && !_active.ContainsKey(c.Id))
                .OrderBy(c => c.CreatedAt)
                .ToList();
            foreach (var command in waiting)
                await StartAsync(command, scheduler, ct);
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
            foreach (var (id, active) in _active.ToList())
            {
                if (!active.Jobs.ContainsKey(result.JobId))
                    continue;
                active.Jobs[result.JobId] = result;
                await CloseIfDoneAsync(id, active, CancellationToken.None);
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task StartAsync(LocalCommand command, JobScheduler scheduler, CancellationToken ct)
    {
        var copies = await state.GetJobCopiesAsync(ct);
        // Without a copy of the jobs yet, the command waits for the first answer of the server.
        if (copies.Count == 0)
            return;

        string? name;
        try
        {
            name = JsonSerializer.Deserialize<RunNowArgs>(command.ArgsJson, ProtocolJson.Options)?.Job;
        }
        catch (JsonException e)
        {
            log($"Orden {command.Id} ilegible: {e.Message}");
            await FailAsync(command, ProtocolErrorCodes.JobNotFound, ct);
            return;
        }

        var jobs = copies.Select(DueJobQueue.Read)
            .Where(j => name is null ? j.Enabled : string.Equals(j.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (name is not null && !jobs.Exists(j => j.Enabled))
        {
            await FailAsync(command, jobs.Count == 0 ? ProtocolErrorCodes.JobNotFound : ProtocolErrorCodes.JobDisabled, ct);
            return;
        }

        if (command.State == LocalCommandState.Queued
            && !await state.UpdateCommandAsync(command with { State = LocalCommandState.Running, UpdatedAt = time.GetUtcNow() }, ct))
            return;
        log($"Orden {command.Id} en curso.");

        var active = new Active([]);
        foreach (var job in jobs.Where(j => j.Enabled))
        {
            var latest = await state.GetLatestRunAsync(job.Id, ct);
            var done = latest is { FinishedAt: not null } && latest.StartedAt >= command.CreatedAt;
            active.Jobs[job.Id] = done ? new JobResult(job.Id, RunStatus.Completed, null) : null;
            if (!done)
                scheduler.RequestRun(job.Id);
        }

        _active[command.Id] = active;
        await CloseIfDoneAsync(command.Id, active, ct);
    }

    private async Task CloseIfDoneAsync(Guid id, Active active, CancellationToken ct)
    {
        if (active.Jobs.Values.Any(r => r is null))
            return;
        _active.Remove(id);
        if (await state.GetCommandAsync(id, ct) is not { } command)
            return;
        var results = active.Jobs.Values.Select(r => new { r!.JobId, status = r.Status.ToString(), r.Code }).ToList();
        var failed = active.Jobs.Values.Any(r => r!.Status != RunStatus.Completed);
        await state.UpdateCommandAsync(command with
        {
            State = failed ? LocalCommandState.Failed : LocalCommandState.Succeeded,
            ResultJson = JsonSerializer.Serialize(new { runs = results }, ProtocolJson.Options),
            UpdatedAt = time.GetUtcNow(),
        }, ct);
    }

    private Task FailAsync(LocalCommand command, string code, CancellationToken ct) =>
        state.UpdateCommandAsync(command with
        {
            State = LocalCommandState.Failed,
            ResultJson = JsonSerializer.Serialize(new { code }, ProtocolJson.Options),
            UpdatedAt = time.GetUtcNow(),
        }, ct);

    public void Dispose() => _turn.Dispose();
}

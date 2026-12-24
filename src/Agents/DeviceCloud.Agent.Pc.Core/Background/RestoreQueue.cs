using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>
/// Runs the <c>restore</c> orders of the command line, one at a time, while there is a connection. An order that is cut by the
/// connection or the process stays running and is taken up again with the same id.
/// </summary>
internal sealed class RestoreQueue(
    IAgentStateStore state, BackgroundAgentServices services, BackgroundAgentOptions options, IJobRunGate gate, Action<string> log)
{
    private const int MaxDownloads = 4;
    private static readonly TimeSpan JobCopiesWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OutputKept = TimeSpan.FromDays(1);

    // Also those whose end could not be written down: they are not run over and over.
    private readonly HashSet<Guid> _ended = [];

    public async Task ServeAsync(IRestoreClient client, BackupProtocolClient protocol, CancellationToken ct)
    {
        Sweep();
        while (!ct.IsCancellationRequested)
        {
            LocalCommand? command = null;
            try
            {
                command = await NextAsync(ct);
                if (command is not null)
                {
                    await HandleAsync(client, protocol, command, ct);
                    continue;
                }

                await Task.Delay(options.CommandPollInterval, services.Time, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
#pragma warning disable CA1031 // The queue outlives a failure to read or write the state.
            catch (Exception e)
#pragma warning restore CA1031
            {
                log($"No se han podido atender las restauraciones: {e.Message}");
                if (command is not null)
                    await AbandonAsync(command, e);
                await Task.Delay(options.CommandPollInterval, services.Time, CancellationToken.None);
            }
        }
    }

    // An order that cannot even be started ends as failed instead of being tried for ever.
    private async Task AbandonAsync(LocalCommand command, Exception cause)
    {
        _ended.Add(command.Id);
        try
        {
            await CloseAsync(command, LocalCommandState.Failed, Failure(cause));
        }
#pragma warning disable CA1031 // The state cannot be written: it is left as it is.
        catch (Exception e)
#pragma warning restore CA1031
        {
            log($"No se ha podido cerrar la restauración {command.Id}: {e.Message}");
        }
    }

    private async Task<LocalCommand?> NextAsync(CancellationToken ct) =>
        (await state.GetCommandsAsync(LocalCommandState.Running, ct))
        .Concat(await state.GetCommandsAsync(LocalCommandState.Queued, ct))
        .Where(c => c.Kind == LocalCommandKind.Restore && !_ended.Contains(c.Id))
        .OrderBy(c => c.CreatedAt)
        .FirstOrDefault();

    private async Task HandleAsync(IRestoreClient client, BackupProtocolClient protocol, LocalCommand command, CancellationToken ct)
    {
        var args = JsonSerializer.Deserialize<RestoreArgs>(command.ArgsJson, ProtocolJson.Options)
            ?? throw new InvalidDataException("La orden de restauración no tiene argumentos.");
        if (!IsAlive(command.RequestedByPid))
        {
            // Nobody reads what a listing or a simulation would say; a real restore was asked to be done.
            if (args.List || args.DryRun)
            {
                log($"Se cancela una consulta de restauración abandonada ({command.Id}).");
                _ended.Add(command.Id);
                await CloseAsync(command, LocalCommandState.Cancelled, null);
                return;
            }

            log($"Se continúa la restauración {command.Id}, que pidió un proceso que ya no está.");
        }

        command = command with { State = LocalCommandState.Running, UpdatedAt = services.Time.GetUtcNow() };
        if (!await state.UpdateCommandAsync(command, ct))
            return;

        var key = RestoreFiles.RunningKey(command.Id);
        await state.SetConfigAsync(new Dictionary<string, string?> { [key] = "1" }, ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var lines = new List<RestoreLine>();
            var running = RunAsync(client, protocol, command, args, lines, cancel.Token);
            await FollowAsync(command, running, cancel);
            RestoreResult result;
            try
            {
                result = await running;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                // Cancelled by the command line, or the connection is over and it goes on later.
                if (!ct.IsCancellationRequested)
                    _ended.Add(command.Id);
                return;
            }
#pragma warning disable CA1031 // Whatever it is, the order ends as failed with its reason.
            catch (Exception e)
#pragma warning restore CA1031
            {
                log($"La restauración {command.Id} ha fallado: {e.Message}");
                result = Failure(e);
                lines.Add(new RestoreLine { Error = result.Error, Path = args.Path });
            }

            _ended.Add(command.Id);
            try
            {
                Write(command.Id, lines);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log($"No se ha podido escribir el resultado de la restauración {command.Id}: {e.Message}");
                result = Failure(e);
            }

            await CloseAsync(command, result.Error is null ? LocalCommandState.Succeeded : LocalCommandState.Failed, result);
        }
        finally
        {
            await state.SetConfigAsync(new Dictionary<string, string?> { [key] = null }, CancellationToken.None);
        }
    }

    // While it runs: tells how far it is and notices that it has been cancelled.
    private async Task FollowAsync(LocalCommand command, Task running, CancellationTokenSource cancel)
    {
        string? told = null;
        while (!running.IsCompleted && !cancel.IsCancellationRequested)
        {
            await Task.WhenAny(running, Task.Delay(options.CommandPollInterval, services.Time, cancel.Token));
            if (running.IsCompleted || cancel.IsCancellationRequested)
                return;

            try
            {
                var current = await state.GetCommandAsync(command.Id, cancel.Token);
                if (current is null || current.State == LocalCommandState.Cancelled)
                {
                    await cancel.CancelAsync();
                    return;
                }

                var items = await state.GetRestoreItemsAsync(command.Id, cancel.Token);
                var progress = items.Count == 0
                    ? null
                    : $"{items.Count(i => i.State != RestoreItemState.Pending)} de {items.Count}";
                if (progress is not null && progress != told)
                {
                    await state.UpdateCommandAsync(
                        command with { ProgressJson = told = progress, UpdatedAt = services.Time.GetUtcNow() }, cancel.Token);
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
            }
#pragma warning disable CA1031 // Progress is only informative: the restore goes on without it.
            catch (Exception e)
#pragma warning restore CA1031
            {
                log($"No se ha podido anotar el avance de la restauración {command.Id}: {e.Message}");
            }
        }
    }

    private async Task<RestoreResult> RunAsync(
        IRestoreClient client, BackupProtocolClient protocol, LocalCommand command, RestoreArgs args, List<RestoreLine> lines,
        CancellationToken ct)
    {
        var roots = await client.ListRootsAsync(ct);
        var matches = args.Root is null ? [.. roots] : roots.Where(r => r.Name == args.Root).ToList();
        if (matches.Count == 0)
            matches = [.. roots.Where(r => r.SpaceName == args.Root)];
        // Every device has a root in the personal Space, also when it never copied into it: one with nothing is not a choice.
        if (args.Root is null && matches.Count > 1)
        {
            var used = new List<DeviceRootDto>();
            foreach (var candidate in matches)
            {
                if (await HasEntriesAsync(client, candidate.NodeId, ct))
                    used.Add(candidate);
            }

            if (used.Count > 0)
                matches = used;
        }

        if (matches.Count == 0)
        {
            lines.Add(new RestoreLine { Error = "root_not_found", Path = args.Root });
            return new RestoreResult(2, "root_not_found");
        }

        if (matches.Count > 1)
        {
            lines.Add(new RestoreLine { Error = "root_required", Roots = [.. matches.Select(r => $"{r.Name} ({r.SpaceName})")] });
            return new RestoreResult(1, "root_required");
        }

        var root = matches[0].NodeId;
        if (args.List)
            return await ListAsync(client, root, args, lines, ct);

        var target = args.Folder is { } folder
            ? new RestoreTarget.Folder(new LocalPath(folder))
            : (RestoreTarget)new RestoreTarget.InPlace();
        if (target is RestoreTarget.InPlace)
            await AwaitJobCopiesAsync(ct);

        var limit = (await protocol.GetProtocolAsync(ct)).Limits.MaxConcurrentRestoreDownloads;
        var engine = new RestoreEngine(
            client, services.Files, services.TrashBin ?? new NoTrashBin(), state, gate, services.Time);
        var report = await engine.RunAsync(
            new RestoreRequest(command.Id, root, args.Path, target)
            {
                VersionId = args.VersionId,
                At = args.At,
                IncludeTrash = args.IncludeTrash,
                Overwrite = args.Overwrite,
                DryRun = args.DryRun,
                MaxConcurrentDownloads = Math.Clamp(limit, 1, MaxDownloads),
            },
            ct);

        if (report.Rejection is { } rejection)
        {
            lines.Add(new RestoreLine { Error = rejection.Reason, Path = rejection.Path?.Value ?? args.Path });
            return new RestoreResult(rejection.Reason == RestoreReasons.VersionNotFound ? 2 : 1, rejection.Reason);
        }

        lines.AddRange(report.Items.Select(i => new RestoreLine
        {
            Path = i.ServerPath,
            LocalPath = i.LocalPath?.Value,
            IsFolder = i.IsFolder,
            State = i.State,
            Reason = i.Reason,
            Replaced = i.Replaced?.Location,
            ReplacedPath = i.Replaced?.Path?.Value,
            Unchanged = i.Unchanged,
        }));
        var wrong = report.Items.Any(i => i.State == RestoreItemState.Failed
            || (i.State == RestoreItemState.Skipped && i.Reason != RestoreReasons.Exists));
        return new RestoreResult(wrong ? 6 : 0);
    }

    private static async Task<bool> HasEntriesAsync(IRestoreClient client, Guid root, CancellationToken ct)
    {
        await foreach (var _ in client.ListAsync(new RestoreListingRequest(root, null, false, null, true, null, null), ct))
            return true;

        return false;
    }

    private static async Task<RestoreResult> ListAsync(
        IRestoreClient client, Guid root, RestoreArgs args, List<RestoreLine> lines, CancellationToken ct)
    {
        var path = args.Path.Trim('/');
        var entries = new List<RestoreEntryDto>();
        var request = new RestoreListingRequest(root, path.Length == 0 ? null : path, true, args.At, args.IncludeTrash, null, null);
        await foreach (var entry in client.ListAsync(request, ct))
            entries.Add(entry);

        if (entries is [{ RelativePath.Length: 0, Kind: "file" } file])
        {
            var until = args.At is null ? DateTimeOffset.MaxValue : DateTimeOffset.Parse(args.At, System.Globalization.CultureInfo.InvariantCulture);
            var versions = await client.ListVersionsAsync(file.NodeId, args.IncludeTrash, ct);
            lines.AddRange(versions.Where(v => v.UploadedAt <= until).OrderByDescending(v => v.UploadedAt).Select(v => new RestoreLine
            {
                VersionId = v.VersionId,
                Size = v.Size,
                Modified = v.SourceMTime,
                Uploaded = v.UploadedAt,
                Current = v.IsCurrent,
                Trashed = file.Trashed,
            }));
        }
        else
        {
            lines.AddRange(entries.Where(e => e.RelativePath.Length > 0).Select(e => new RestoreLine
            {
                Path = e.RelativePath,
                IsFolder = e.Kind != "file",
                Size = e.Size,
                Modified = e.SourceMTime,
                Trashed = e.Trashed,
            }));
        }

        return new RestoreResult(0);
    }

    // Restoring in place needs to know the source folders, and a process that has just started may not have them yet.
    private async Task AwaitJobCopiesAsync(CancellationToken ct)
    {
        var from = services.Time.GetTimestamp();
        while ((await state.GetJobCopiesAsync(ct)).Count == 0 && services.Time.GetElapsedTime(from) < JobCopiesWait)
            await Task.Delay(options.CommandPollInterval, services.Time, ct);
    }

    private static RestoreResult Failure(Exception e) => e switch
    {
        ProtocolException { Status: HttpStatusCode.NotFound } => new(2, "not_found"),
        ProtocolException p => new(2, p.Code ?? "server_error"),
        HttpRequestException => new(2, "server_unreachable"),
        IOException io when (io.HResult & 0xFFFF) is 28 or 39 or 112 => new(6, RestoreReasons.DiskFull),
        IOException => new(6, RestoreReasons.WriteFailed),
        UnauthorizedAccessException => new(6, RestoreReasons.AccessDenied),
        _ => new(2, "unexpected"),
    };

    private async Task CloseAsync(LocalCommand command, LocalCommandState end, RestoreResult? result) =>
        await state.UpdateCommandAsync(
            command with
            {
                State = end,
                ResultJson = result is null ? null : JsonSerializer.Serialize(result, ProtocolJson.Options),
                UpdatedAt = services.Time.GetUtcNow(),
            },
            CancellationToken.None);

    // Private from the start, and complete once it has its name.
    private void Write(Guid commandId, List<RestoreLine> lines)
    {
        var path = RestoreFiles.Output(services.Environment.Paths.State, commandId);
        var temporary = path + ".tmp";
        var creation = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            creation.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(new FileStream(temporary, creation), new UTF8Encoding(false)))
        {
            foreach (var line in lines)
                writer.WriteLine(JsonSerializer.Serialize(line, ProtocolJson.Options));
        }

        File.Move(temporary, path, overwrite: true);
    }

    // What no command line came to collect.
    private void Sweep()
    {
        try
        {
            var limit = services.Time.GetUtcNow() - OutputKept;
            foreach (var file in Directory.EnumerateFiles(services.Environment.Paths.State.Value, RestoreFiles.Pattern))
            {
                if (File.GetLastWriteTimeUtc(file) < limit.UtcDateTime)
                    File.Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"No se han podido borrar los resultados antiguos de restauraciones: {e.Message}");
        }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
#pragma warning disable CA1031 // A process that cannot be looked into is one that exists.
        catch (Exception)
#pragma warning restore CA1031
        {
            return true;
        }
    }

    // Without a trash bin what is replaced is renamed aside.
    private sealed class NoTrashBin : ITrashBin
    {
        public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct) => Task.FromResult(TrashResult.NotAvailable);
    }
}

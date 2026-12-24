using System.CommandLine;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Cli.Commands;

/// <summary>
/// Leaves a <c>restore</c> order to the process that owns the credential, the background one or, without it, one started here, and
/// shows what it did.
/// </summary>
public static class RestoreCommand
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan CancelWait = TimeSpan.FromSeconds(10);

    public static Command Create(CliContext context)
    {
        var path = new Argument<string>("ruta") { Description = "Ruta que se restaura, dentro de la raíz del equipo." };
        var root = new Option<string>("--root") { Description = "Raíz (o Espacio) en la que está la ruta, si hay varias." };
        var version = new Option<string>("--version") { Description = "Versión concreta de un fichero (se ven con --list)." };
        var at = new Option<string>("--at") { Description = "Estado en una fecha (aaaa-mm-dd) o instante con zona horaria." };
        var includeTrash = new Option<bool>("--include-trash") { Description = "Incluye lo que está en la papelera." };
        var to = new Option<string>("--to") { Description = "Carpeta en la que se restaura." };
        var inPlace = new Option<bool>("--in-place") { Description = "Restaura en las carpetas de origen." };
        var overwrite = new Option<bool>("--overwrite") { Description = "Sustituye lo que ya exista (no lo borra)." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Dice lo que haría, sin escribir nada." };
        var list = new Option<bool>("--list") { Description = "Lista las Versiones de un fichero o el contenido de una carpeta." };

        var command = new Command("restore", "Restaura ficheros y carpetas desde el servidor.")
        {
            path, root, version, at, includeTrash, to, inPlace, overwrite, dryRun, list,
        };
        command.SetAction(async (parse, ct) =>
        {
            var text = parse.GetValue(path)!;
            var relative = text.Replace('\\', OperatingSystem.IsWindows() ? '/' : '\\').Trim('/');
            var versionText = parse.GetValue(version);
            var atText = parse.GetValue(at);
            var folder = parse.GetValue(to);
            var listing = parse.GetValue(list);
            var versionId = Guid.Empty;
            string? instant = null;

            string? wrong = null;
            if (relative.Split('/').Any(s => s is "." or ".."))
                wrong = "La ruta no puede contener «.» ni «..».";
            else if (folder is not null && parse.GetValue(inPlace))
                wrong = "No se pueden usar a la vez --to y --in-place.";
            else if (folder is { Length: 0 })
                wrong = "--to necesita una carpeta.";
            else if (listing && (folder is not null || versionText is not null || parse.GetValue(inPlace)
                || parse.GetValue(overwrite) || parse.GetValue(dryRun)))
                wrong = "--list solo admite --root, --at y --include-trash (no --to, --in-place, --overwrite, --dry-run ni --version).";
            else if (versionText is not null && atText is not null)
                wrong = "No se pueden usar a la vez --version y --at.";
            else if (versionText is not null && !Guid.TryParse(versionText, out versionId))
                wrong = "--version no es un identificador de Versión (se ven con --list).";
            else if (versionText is not null && (relative.Length == 0 || text.EndsWith('/')))
                wrong = "--version solo vale para un fichero, no para una carpeta.";
            else if (atText is not null)
            {
                if (RestoreAt.TryParse(atText, context.TimeZone, out var parsed))
                    instant = parsed;
                else
                    wrong = "--at no es válido: usa aaaa-mm-dd o un instante con zona, como 2026-10-15T10:00:00+02:00.";
            }

            if (wrong is not null)
            {
                context.Error.WriteLine(wrong);
                return CliExit.Usage;
            }

            string? destination = null;
            if (!listing && !parse.GetValue(inPlace))
            {
                var name = folder ?? RestoreEngine.DefaultFolderName(
                    TimeZoneInfo.ConvertTime(context.Services.Time.GetUtcNow(), context.TimeZone));
                destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(name, context.CurrentDirectory));
            }

            var args = new RestoreArgs(
                relative, parse.GetValue(root), versionText is null ? null : versionId, instant, parse.GetValue(includeTrash),
                destination, parse.GetValue(overwrite), parse.GetValue(dryRun), listing);
            return await RunAsync(context, args, parse.GetValue<bool>("--allow-privileged"), ct);
        });
        return command;
    }

    private static async Task<int> RunAsync(CliContext context, RestoreArgs args, bool allowPrivileged, CancellationToken ct)
    {
        if (!await Session.CheckAsync(context, allowPrivileged, ct))
            return CliExit.Usage;

        if (await Session.CredentialAsync(context, ct) is not { } credential)
            return Foreground.Relink(context);

        await using var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        var alone = held is not null;
        if (alone)
        {
            await using var owner = await context.Services.OpenState(ct);
            if (await Foreground.ConnectAsync(
                context, credential, owner, "No se ha restaurado nada.", "Restauración cancelada.", ct) is { } refused)
            {
                return refused;
            }
        }

        await using var state = await Session.TryOpenStateAsync(context, ct);
        if (state is null)
        {
            context.Error.WriteLine("Ya hay un agente en marcha y su estado todavía no está disponible; inténtalo en un momento.");
            return CliExit.Busy;
        }

        // Without a background process, a note left by an older run says nothing: the server has just answered.
        if (!alone && await Foreground.BlockedAsync(context, state, ct) is { } blocked)
            return blocked;

        var added = await Session.AddCommandAsync(
            context, state, LocalCommandKind.Restore, JsonSerializer.Serialize(args, ProtocolJson.Options), ct);
        var id = added.Id;

        using var stop = new CancellationTokenSource();
        Task<BackgroundExit>? agent = null;
        try
        {
            if (alone)
            {
                await held!.DisposeAsync();
                agent = StartAgent(context, stop.Token);
            }

            return await FollowAsync(context, state, id, args, async () => agent ??= await StartIfFreeAsync(context, state, added.CreatedAt, stop.Token, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelAsync(context, state, id);
            context.Error.WriteLine((args.List || args.DryRun ? "Consulta cancelada. " : "Restauración cancelada. ") + Repeat(args));
            return CliExit.Interrupted;
        }
        finally
        {
            await stop.CancelAsync();
            // A failure of the agent has been told while following the order.
            if (agent is not null)
                await Task.WhenAny(agent);
        }
    }

    private static Task<BackgroundExit> StartAgent(CliContext context, CancellationToken stop)
    {
        var options = context.Options with
        {
            AllowPrivileged = true,
            Scheduler = context.Options.Scheduler with { RequestedOnly = true },
        };
        // Nothing is scanned by itself here: no folder is watched.
        var services = context.Services with { ChangeWatcher = null };
        return Task.Run(() => new BackgroundAgent(services, options).RunAsync(stop), CancellationToken.None);
    }

    // Whoever had the instance may end before the order does: then it is run here.
    private static async Task<Task<BackgroundExit>?> StartIfFreeAsync(
        CliContext context, IAgentStateStore state, DateTimeOffset asked, CancellationToken stop, CancellationToken ct)
    {
        var free = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        if (free is null)
            return null;

        // Looked at while the instance is held: an agent that was told to stop, or a device that is being unlinked,
        // is not replaced.
        var dismissed = await Foreground.DismissedAsync(context, state, asked, ct);
        await free.DisposeAsync();
        return dismissed == Dismissal.None ? StartAgent(context, stop) : null;
    }

    private static async Task<int> FollowAsync(
        CliContext context, IAgentStateStore state, Guid id, RestoreArgs args, Func<Task<Task<BackgroundExit>?>> takeOver,
        CancellationToken ct)
    {
        string? shown = null;
        Task<BackgroundExit>? agent = null;
        var look = TimeSpan.Zero;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var dismissed = Dismissal.None;
            if (agent is not { IsCompleted: false } && await state.GetCommandAsync(id, ct) is { State: LocalCommandState.Queued or LocalCommandState.Running } open)
                dismissed = await Foreground.DismissedAsync(context, state, open.CreatedAt, ct);
            if (dismissed == Dismissal.Unlinked)
            {
                // The state is about to be deleted: it is let go of at once.
                context.Error.WriteLine("Este equipo se ha desvinculado; la restauración no se hará.");
                return CliExit.Relink;
            }

            if (dismissed == Dismissal.Stopped && agent is null)
            {
                await CancelAsync(context, state, id);
                context.Error.WriteLine("El agente se ha detenido antes de terminar. " + Repeat(args));
                return CliExit.Server;
            }

            if (waited.Elapsed >= look)
            {
                look = waited.Elapsed + TimeSpan.FromSeconds(2);
                agent = await takeOver();
            }

            // Asked before reading the order, which may have been closed just before the agent ended.
            var gone = agent?.IsCompleted ?? false;
            var command = await state.GetCommandAsync(id, ct)
                ?? throw new InvalidOperationException("La orden ha desaparecido del estado local.");
            if (command.State is LocalCommandState.Succeeded or LocalCommandState.Failed or LocalCommandState.Cancelled)
                return Report(context, command, args);

            if (command.ProgressJson is { } progress && progress != shown)
                context.Out.WriteLine($"Progreso: {Text.Clean(shown = progress)}");

            if (await Foreground.BlockedAsync(context, state, ct) is { } blocked)
            {
                await CancelAsync(context, state, id);
                return blocked;
            }

            if (gone)
            {
                // The agent started here has been stopped or has failed, and nobody else is going to do it.
                await CancelAsync(context, state, id);
                var failure = agent!.Exception?.GetBaseException().Message;
                context.Error.WriteLine("El agente se ha detenido antes de terminar. " + Repeat(args)
                    + (failure is null ? "" : $" Motivo: {Text.Clean(SecretRedactor.Redact(failure))}"));
                return CliExit.Server;
            }

            await Task.Delay(Poll, ct);
        }
    }

    private static async Task CancelAsync(CliContext context, IAgentStateStore state, Guid id)
    {
        if (await state.GetCommandAsync(id) is not { } command)
            return;

        await state.UpdateCommandAsync(command with { State = LocalCommandState.Cancelled, UpdatedAt = context.Services.Time.GetUtcNow() });
        Session.Signal(context);

        // Until whoever runs it has let go of the files.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < CancelWait
            && await state.GetConfigAsync(RestoreFiles.RunningKey(id)) is not null)
        {
            await Task.Delay(Poll);
        }
    }

    private static string Repeat(RestoreArgs args) => args switch
    {
        { List: true } or { DryRun: true } => "Repite la orden.",
        { Folder: { } target } => "Lo ya restaurado se conserva; para completarla, repite la orden "
            + $"con --to «{Text.Clean(target)}».",
        _ => "Lo ya restaurado se conserva; para completarla, repite la orden con --in-place.",
    };

    private static int Report(CliContext context, LocalCommand command, RestoreArgs args)
    {
        var result = command.ResultJson is { } json ? JsonSerializer.Deserialize<RestoreResult>(json, ProtocolJson.Options) : null;
        var file = RestoreFiles.Output(context.Services.Environment.Paths.State, command.Id);
        var summary = new RestoreSummary(context, args);
        var read = File.Exists(file);
        if (read)
        {
            foreach (var line in File.ReadLines(file))
                summary.Add(JsonSerializer.Deserialize<RestoreLine>(line, ProtocolJson.Options)!);
            File.Delete(file);
        }

        if (command.State == LocalCommandState.Cancelled)
        {
            context.Error.WriteLine("La orden se ha cancelado.");
            return CliExit.Interrupted;
        }

        if (result?.Error is { } error)
        {
            // Why the Device may not restore at all is said even after some files.
            if (!read || result.Exit is CliExit.Relink or CliExit.ProtocolUnsupported)
                context.Error.WriteLine(RestoreSummary.Explain(error, args.Path));
            return result.Exit;
        }

        if (result is null || !read)
        {
            context.Error.WriteLine("La orden ha terminado sin resultado.");
            return CliExit.Server;
        }

        summary.Close();
        return result.Exit;
    }
}

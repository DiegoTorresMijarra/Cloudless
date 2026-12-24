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

        if (await Session.CredentialAsync(context, ct) is null)
            return Relink(context);

        await using var held = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        var alone = held is not null;
        if (alone)
        {
            await using var owner = await context.Services.OpenState(ct);
        }

        await using var state = await Session.TryOpenStateAsync(context, ct);
        if (state is null)
        {
            context.Error.WriteLine("Ya hay un agente en marcha y su estado todavía no está disponible; inténtalo en un momento.");
            return CliExit.Busy;
        }

        if (await BlockedAsync(context, state, ct) is { } blocked)
            return blocked;

        var added = await Session.AddCommandAsync(
            context, state, LocalCommandKind.Restore, JsonSerializer.Serialize(args, ProtocolJson.Options), ct);
        var id = added.Id;

        using var stop = new CancellationTokenSource();
        Task? agent = null;
        try
        {
            if (alone)
            {
                await held!.DisposeAsync();
                agent = StartAgent(context, stop.Token);
            }

            return await FollowAsync(context, state, id, args, async () => agent ??= await StartIfFreeAsync(context, stop.Token, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelAsync(context, state, id);
            context.Error.WriteLine(args switch
            {
                { List: true } or { DryRun: true } => "Consulta cancelada.",
                { Folder: { } target } => "Restauración cancelada. Lo ya restaurado se conserva; para completarla, repite la orden "
                    + $"con --to «{Text.Clean(target)}».",
                _ => "Restauración cancelada. Lo ya restaurado se conserva; para completarla, repite la orden con --in-place.",
            });
            return CliExit.Interrupted;
        }
        finally
        {
            await stop.CancelAsync();
            if (agent is not null)
                await agent;
        }
    }

    private static Task StartAgent(CliContext context, CancellationToken stop)
    {
        var options = context.Options with
        {
            AllowPrivileged = true,
            Scheduler = context.Options.Scheduler with { RequestedOnly = true },
        };
        return Task.Run(() => new BackgroundAgent(context.Services, options).RunAsync(stop), CancellationToken.None);
    }

    // Whoever had the instance may end before the order does: then it is run here.
    private static async Task<Task?> StartIfFreeAsync(CliContext context, CancellationToken stop, CancellationToken ct)
    {
        var free = await context.Services.Environment.TryAcquireInstanceLockAsync(ct);
        if (free is null)
            return null;

        await free.DisposeAsync();
        return StartAgent(context, stop);
    }

    private static async Task<int> FollowAsync(
        CliContext context, IAgentStateStore state, Guid id, RestoreArgs args, Func<Task> takeOver, CancellationToken ct)
    {
        string? shown = null;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var command = await state.GetCommandAsync(id, ct)
                ?? throw new InvalidOperationException("La orden ha desaparecido del estado local.");
            if (command.State is LocalCommandState.Succeeded or LocalCommandState.Failed or LocalCommandState.Cancelled)
                return Report(context, command, args);

            if (command.ProgressJson is { } progress && progress != shown)
                context.Out.WriteLine($"Progreso: {Text.Clean(shown = progress)}");

            if (await BlockedAsync(context, state, ct) is { } blocked)
            {
                await CancelAsync(context, state, id);
                return blocked;
            }

            if (waited.Elapsed > TimeSpan.FromSeconds(2))
            {
                await takeOver();
                waited.Restart();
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

    private static async Task<int?> BlockedAsync(CliContext context, IAgentStateStore state, CancellationToken ct)
    {
        if (await state.GetConfigAsync(AgentConfigKeys.CredentialState, ct) == "RelinkRequired")
            return Relink(context);

        if ((await state.GetStatusNotesAsync(ct)).FirstOrDefault(n => n.Key == "protocolUnsupported") is not { } note)
            return null;

        context.Error.WriteLine(Notes.Describe(note, []));
        return CliExit.ProtocolUnsupported;
    }

    private static int Relink(CliContext context)
    {
        context.Error.WriteLine("Este equipo está revocado o sin vincular: hay que vincular de nuevo con «devicecloud-agent link».");
        return CliExit.Relink;
    }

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
            if (!read)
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

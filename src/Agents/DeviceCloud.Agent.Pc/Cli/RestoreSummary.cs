using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>Writes, line by line, what a <c>restore</c> order answered, and counts the files.</summary>
internal sealed class RestoreSummary(CliContext context, RestoreArgs args)
{
    private int _restored;
    private int _unchanged;
    private int _skipped;
    private int _overwritten;
    private int _renamed;
    private int _failed;

    public void Add(RestoreLine line)
    {
        if (line.Error is { } error)
        {
            context.Error.WriteLine(Explain(error, line.Path ?? args.Path));
            foreach (var root in line.Roots ?? [])
                context.Error.WriteLine($"  {Text.Clean(root)}");
            return;
        }

        if (line.VersionId is { } version)
        {
            context.Out.WriteLine($"{version}  {line.Size} bytes  modificado {Text.When(line.Modified)}  "
                + $"subido {Text.When(line.Uploaded)}{(line.Current ? "  actual" : "")}{Trash(line)}");
            return;
        }

        if (line.State is not { } state)
        {
            context.Out.WriteLine(line.IsFolder
                ? $"{Text.Clean(line.Path)}/{Trash(line)}"
                : $"{Text.Clean(line.Path)}  {line.Size} bytes  {Text.When(line.Modified)}{Trash(line)}");
            return;
        }

        var where = Text.Clean(line.LocalPath ?? line.Path);
        switch (state)
        {
            case RestoreItemState.Failed:
                _failed++;
                context.Error.WriteLine($"Fallido: {where}: {Explain(line.Reason, where)}");
                break;
            case RestoreItemState.Skipped:
                _skipped++;
                context.Out.WriteLine($"Saltado: {where}: {Explain(line.Reason, where)}");
                break;
            case RestoreItemState.Pending when !line.IsFolder:
                if (line.Reason == RestoreReasons.Exists)
                {
                    _overwritten++;
                    context.Out.WriteLine($"se sobrescribiría: {where}");
                }
                else
                {
                    _restored++;
                    context.Out.WriteLine($"se restauraría: {where}");
                }

                break;
            case RestoreItemState.Done when !line.IsFolder:
                if (line.Unchanged)
                {
                    _unchanged++;
                    break;
                }

                _restored++;
                if (line.Replaced == ReplacedFileLocation.Trash)
                {
                    _overwritten++;
                    context.Out.WriteLine($"Sobrescrito (el anterior está en la papelera): {where}");
                }
                else if (line.Replaced == ReplacedFileLocation.Renamed)
                {
                    _renamed++;
                    var aside = line.ReplacedPath is { } renamed ? $" como {Text.Clean(renamed)}" : "";
                    context.Out.WriteLine($"Renombrado el anterior{aside}: {where}");
                }

                break;
        }
    }

    public void Close()
    {
        if (args.List)
            return;

        if (args.DryRun)
        {
            context.Out.WriteLine("Simulación: no se ha escrito nada ni se han comparado los contenidos.");
            context.Out.WriteLine($"Se restaurarían: {_restored}");
            context.Out.WriteLine($"Se sobrescribirían: {_overwritten}");
        }
        else
        {
            if (args.Folder is { } folder)
                context.Out.WriteLine($"Carpeta: {Text.Clean(folder)}");
            context.Out.WriteLine($"Restaurados: {_restored}");
            context.Out.WriteLine($"Ya iguales: {_unchanged}");
            context.Out.WriteLine($"Sobrescritos: {_overwritten}");
            context.Out.WriteLine($"Renombrados: {_renamed}");
        }

        context.Out.WriteLine($"Saltados: {_skipped}");
        context.Out.WriteLine($"Fallidos: {_failed}");
    }

    public static string Explain(string? code, string? path)
    {
        var what = Text.Clean(path);
        return code switch
        {
            "root_required" => "Este equipo tiene varias raíces: indica una con --root.",
            "root_not_found" => $"No se ha encontrado la raíz «{what}».",
            "not_found" => $"No se ha encontrado «{what}».",
            "server_unreachable" => "No se puede conectar con el servidor.",
            "relink_required" => "Este equipo está revocado o sin vincular: hay que vincular de nuevo con «devicecloud-agent link».",
            "protocol_unsupported" => "El servidor no admite esta versión del agente: hay que actualizar el agente.",
            RestoreReasons.Exists => "ya existe (usa --overwrite para sustituirlo).",
            RestoreReasons.ReparsePointInPath => "hay un enlace en la ruta y no se sigue.",
            RestoreReasons.PathOutsideDestination => "la ruta queda fuera del destino.",
            RestoreReasons.HashMismatch => "lo descargado no coincide con el original.",
            RestoreReasons.VersionNotFound => $"No se ha encontrado la Versión pedida de «{what}».",
            RestoreReasons.NotAFile => $"«{what}» no es un fichero: --version solo vale para un fichero.",
            RestoreReasons.DestinationWritableByOthers =>
                $"Se rechaza el destino «{what}» (destination_writable_by_others): otros usuarios pueden escribir en él y podrían "
                + "desviar o cambiar lo restaurado. Elige una carpeta dentro de la tuya, por ejemplo --to ~/restaurado.",
            RestoreReasons.NotADirectory => $"El destino «{what}» no es una carpeta (not_a_directory).",
            RestoreReasons.AccessDenied => $"Sin permiso para escribir en «{what}» (access_denied).",
            RestoreReasons.DiskFull => "No queda espacio en el disco (disk_full).",
            RestoreReasons.WriteFailed => "No se ha podido escribir (write_failed).",
            RestoreReasons.SourceNotConfigured => "no hay ninguna carpeta de origen configurada para esta ruta; usa --to.",
            _ => $"La restauración ha fallado ({Text.Clean(code)}).",
        };
    }

    private static string Trash(RestoreLine line) => line.Trashed ? "  (en la papelera)" : "";
}

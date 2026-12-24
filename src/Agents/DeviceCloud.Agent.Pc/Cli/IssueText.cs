using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>What a Run could not copy, in the words of the web.</summary>
internal static class IssueText
{
    public static string Describe(LocalRunIssue issue)
    {
        var source = Text.Clean(issue.SourceName);
        var where = string.IsNullOrEmpty(issue.RelativePath) ? source : $"{source}/{Text.Clean(issue.RelativePath)}";
        return issue.Code switch
        {
            ClientIssueCodes.SourceNotFound => $"{source}: no se encontró el origen en el equipo",
            ClientIssueCodes.SourceUnsupported => $"{source}: el origen está en una unidad de red y no se puede copiar",
            ClientIssueCodes.SourceChanged => $"{source}: el origen ya no es la misma carpeta",
            ClientIssueCodes.SourceSuspiciousEmpty => $"{source}: el origen apareció vacío y no se ha aplicado ningún borrado",
            ClientIssueCodes.Unreadable => $"{where}: no se pudo leer (sin permiso o con un error de lectura)",
            ClientIssueCodes.FileLocked => $"{where}: estaba bloqueado por otro programa",
            ClientIssueCodes.FileChanging => $"{where}: cambiaba mientras se leía",
            ClientIssueCodes.SymlinkSkipped => $"{where}: enlace simbólico omitido",
            ClientIssueCodes.CloudPlaceholderSkipped => $"{where}: solo está en otra nube, omitido",
            ClientIssueCodes.InvalidName => $"{where}: tiene un nombre que no se puede copiar",
            ClientIssueCodes.PathTooLong => $"{where}: la ruta es demasiado larga",
            ClientIssueCodes.TooLarge => $"{where}: es demasiado grande",
            ClientIssueCodes.NameConflict => $"{where}: ya está copiado otro con el mismo nombre (solo cambian mayúsculas o acentos)",
            _ => $"{where}: {Text.Clean(issue.Code)}",
        };
    }
}

namespace DeviceCloud.Approvals.Contracts;

/// <summary>
/// The words for the codes that the person who confirms would otherwise read in a summary, a detail or a warning.
/// They are the ones of the PWA; a code that is not here is written as it comes.
/// </summary>
public static class ReadableWords
{
    public static string Action(string code) => code switch
    {
        "read" => "Leer",
        "write" => "Escribir",
        "delete" => "Borrar",
        "restore" => "Restaurar",
        "move" => "Mover",
        "history" => "Ver el historial",
        "share" => "Compartir",
        "admin" => "Administrar",
        "backup.manage" => "Gestionar copias",
        "token.issue" => "Emitir tokens",
        _ => code,
    };

    public static string Actions(IEnumerable<string> codes) => string.Join(", ", codes.Select(Action));

    public static string Role(string code) => code switch
    {
        "user" => "Usuario",
        "admin" => "Administrador",
        "superadmin" => "Superadministrador",
        _ => code,
    };

    public static string DeleteMode(string code) => code switch
    {
        "keep" => "se conservan",
        "propagate" => "se propagan",
        _ => code,
    };
}

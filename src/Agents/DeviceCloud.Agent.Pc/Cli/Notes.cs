using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Commands;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>The status notes in words. Only the listed fields are read: a note is never printed whole.</summary>
internal static class Notes
{
    public static string Describe(StatusNote note, IReadOnlyList<JobStatusInfo> jobs)
    {
        using var data = Parse(note.Json);
        string Field(string name) =>
            data.RootElement.ValueKind == JsonValueKind.Object && data.RootElement.TryGetProperty(name, out var value)
                ? Text.Clean(value.ToString())
                : "?";
        string Job(string id) => Text.Clean(jobs.FirstOrDefault(j => j.Id.ToString() == id)?.Name ?? id);

        var parts = note.Key.Split(':', 3);
        return parts[0] switch
        {
            "relinkRequired" => "Equipo revocado o pendiente de revincular: genera un código en la PWA y usa «link».",
            "protocolUnsupported" =>
                $"El servidor no admite esta versión del agente (protocolo mínimo {Field("minimum")}, actual {Field("current")}). Actualiza el agente.",
            "updateAvailable" => $"Hay una versión nueva ({Field("version")}): descárgala desde la PWA (Dispositivos → Instalar el agente)",
            "caCertificate" => "No se puede usar el certificado raíz propio guardado; revincula con --ca-cert.",
            "runRejected" => $"El servidor ha rechazado la copia de «{Field("job")}» ({Field("code")}).",
            "unreadableSchedule" => $"La pauta de «{Field("job")}» no se entiende: no se programa.",
            "clockSkew" => "El reloj del equipo no coincide con el del servidor.",
            "quota_exceeded" when parts.Length > 1 => $"Sin cuota para completar la copia de «{Job(parts[1])}».",
            "source_suspicious_empty" when parts.Length > 2 =>
                $"La carpeta «{Text.Clean(parts[2])}» de «{Job(parts[1])}» está vacía y antes no: no se borra nada en el servidor. "
                + "Si la has vaciado a propósito, borra su contenido desde la PWA; se revisa en la próxima reconciliación.",
            _ => Text.Clean(note.Key),
        };
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}");
        }
    }
}

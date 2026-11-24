---
id: 0384
titulo: Crear las tools MCP de consulta y lanzamiento del export con el alcance de E8
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0025, ADR-0009]
depende_de: [0264, 0268, 0366, 0376]
estado: pendiente
---

## Contexto
Decisión del usuario: tools para consultar discos y exports y para lanzar el export de un disco registrado y conectado, con las reglas de alcance de E8. Visibilidad decidida en la revisión del PR #22 (U2, resuelve [Q128](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ver [mcp.md §14](../../docs/modules/mcp.md#14-ampliaciones-de-e10).

## Alcance
- Tools `list_export_targets`, `list_export_candidates`, `list_export_runs`, `get_export_run` (consulta) y `run_export` (operación directa con el perfil por defecto), con sus anotaciones. `run_export` es de **clase cara** (`Mcp:RateLimit:ExpensiveCallsPerMinute`, mcp.md §8) y devuelve `device_not_eligible` (no `device_not_active`) para un Dispositivo revocado, en `relink_required` o Android.
- Regla de visibilidad de [mcp.md §14.1](../../docs/modules/mcp.md#141-qué-destinos-ve-una-ia): todas las raíces en el alcance de la credencial y legibles sin bases privilegiadas, y además Dispositivo PC del dueño, o Destino del servidor de alcance parcial con un dueño superadmin; servidor completo nunca (`target_not_found`).
- Raíces filtradas con `AuthorizeManyAsUserAsync`; sin rutas del equipo; sin `registeredTargetName` de Destinos no visibles; incidencias como dato no confiable.

## Fuera de alcance
- `configure_replication` (0385).

## Criterios de aceptación
```gherkin
Escenario: Destino de un PC visible
  Dado un Token de IA de "ana" con alcance "Fotos" y read
  Y un Destino del portátil de "ana" con la raíz "Fotos"
  Cuando llama a list_export_targets
  Entonces lo recibe con su estado y su último resultado

Escenario: Destino del servidor de alcance parcial
  Dado un Token de IA del superadmin con alcance sobre el Espacio "Familia", que puede leer como propietario
  Y un Destino del servidor con la raíz "Familia"
  Cuando llama a run_export de ese Destino
  Entonces se lanza la Ejecución con requestedVia Mcp

Escenario: permiso denegado, raíz legible solo con bases privilegiadas
  Dado un Destino del servidor con la raíz "Casa de luis", que el superadmin solo lee en su Sesión Pwa
  Cuando su Token de IA llama a list_export_targets
  Entonces no aparece

Escenario: permiso denegado, servidor completo
  Dado un Destino del servidor de alcance "servidor completo"
  Cuando cualquier credencial de IA llama a run_export
  Entonces target_not_found

Escenario: permiso denegado, Destino del servidor y usuario normal
  Dado un Token de IA de "luis" (user) con alcance sobre la raíz de un Destino del servidor
  Cuando llama a list_export_targets
  Entonces no aparece

Escenario: error, export en curso
  Cuando llama a run_export con una Ejecución activa
  Entonces export_run_active

Escenario: error, Dispositivo no elegible
  Dado un Destino de un PC cuyo Dispositivo está revocado o en relink_required
  Cuando llama a run_export
  Entonces device_not_eligible (no device_not_active)

Escenario: clase cara
  Dado una credencial que ya hizo 20 llamadas caras en el último minuto
  Cuando llama a run_export
  Entonces rate_limited con retryAfterSeconds, igual que con read_text
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de visibilidad (PC del dueño, servidor parcial con superadmin, servidor completo, alcance, `read` sin bases, otro usuario) |
| Contrato MCP | Tools con el cliente del SDK (0295) |

## Notas de diseño
- Sin *override* del perfil desde MCP (decisión del agente).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0435
titulo: Crear las tools MCP de consulta y lanzamiento de la réplica con las reglas de E10
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0035, ADR-0025, ADR-0024, ADR-0044]
depende_de: [0421, 0434]
estado: pendiente
---

## Contexto
Decisión del usuario: MCP con las mismas reglas que E10 tras Q128: consultar y lanzar las de alcance parcial; nunca las de servidor completo. Ver [mcp.md §15](../../docs/modules/mcp.md#15-ampliaciones-de-e11) y [replication-s3.md §19](../../docs/modules/replication-s3.md#19-mcp-y-aprobaciones).

## Alcance
- Visibilidad por vínculo (§15.1): dueño superadmin; raíz en el alcance y legible sin bases (`AuthorizeManyAsUserAsync`); nunca servidor completo ni `Detached`; un Destino `ReadOnly` no es visible.
- Las tools de E10 ya solo aceptan `LocalDisk` (0434); este issue añade sus escenarios con Destinos S3.
- Tools `list_replicas` y `run_replica` con sus anotaciones; `list_export_runs` y `get_export_run` aceptan Ejecuciones de réplica de vínculos visibles.
- `run_replica` con `requestedVia = Mcp` y el contexto de auditoría; `manual_run_required` si el vínculo lo exige; es de **clase cara** (`Mcp:RateLimit:ExpensiveCallsPerMinute`, mcp.md §8).
- Nada de credenciales, prefijo, contenedor ni kit en las respuestas.

## Fuera de alcance
- `configure_replication` (0436).

## Criterios de aceptación
```gherkin
Escenario: vínculo visible
  Dado un Token de IA del superadmin con alcance sobre /Familia, un Destino S3 «Nube A» con vínculos /Familia/Fotos y /Trabajo, y un Destino S3 «Nube B» con su único vínculo de servidor completo
  Cuando llama a list_replicas
  Entonces ve «Nube A» solo con el vínculo /Familia/Fotos y no ve «Nube B»

Escenario: lanzar
  Cuando llama a run_replica con ese vínculo
  Entonces se crea la Ejecución con requestedVia Mcp

Escenario: servidor completo
  Cuando llama a run_replica con el vínculo de servidor completo de «Nube B»
  Entonces binding_not_found

Escenario: tool de E10 con un Destino S3
  Cuando llama a run_export con el targetId de «Nube A»
  Entonces target_not_found, y list_export_targets no lo incluye

Escenario: Destino en solo lectura
  Dado un Destino S3 ReadOnly con vínculos Detached
  Cuando la IA llama a list_replicas
  Entonces no aparece

Escenario: permiso denegado, credencial de un usuario no superadmin
  Dado un Token de IA de un admin con alcance sobre /Familia
  Cuando llama a list_replicas
  Entonces la lista está vacía

Escenario: sin bases privilegiadas
  Dado un vínculo cuya raíz el superadmin solo lee por su rol
  Cuando su Token de IA llama a list_replicas
  Entonces ese vínculo no aparece

Escenario: tras reconectar
  Dado un vínculo con ManualRunRequired
  Cuando la IA llama a run_replica
  Entonces manual_run_required

Escenario: clase cara
  Dado una credencial que ya hizo 20 llamadas caras en el último minuto
  Cuando llama a run_replica
  Entonces rate_limited con retryAfterSeconds
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato MCP | Esquemas y anotaciones de las tools |
| Integración | Visibilidad con Tokens y Sesiones `OAuthClient` con concesión |

## Notas de diseño
- Unidad de visibilidad: el vínculo **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

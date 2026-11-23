---
id: 0384
titulo: Crear las tools MCP de consulta y lanzamiento del export con el alcance de E8
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0025, ADR-0009]
depende_de: [0264, 0268, 0376]
estado: pendiente
---

## Contexto
Decisión del usuario: tools para consultar discos y exports y para lanzar el export de un disco registrado y conectado, con las reglas de alcance de E8. Visibilidad provisional ([Q128](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)): solo Destinos de PCs del dueño. Ver [mcp.md §14](../../docs/modules/mcp.md#14-ampliaciones-de-e10).

## Alcance
- Tools `list_export_targets`, `list_export_candidates`, `list_export_runs`, `get_export_run` (consulta) y `run_export` (operación directa con el perfil por defecto), con sus anotaciones.
- Regla de visibilidad de §14.1 (Dispositivo PC del dueño, todas las raíces en el alcance y legibles); Destinos del servidor nunca visibles (`target_not_found`).
- Sin rutas del equipo en las respuestas; incidencias como dato no confiable.

## Fuera de alcance
- `configure_replication` (0385).

## Criterios de aceptación
```gherkin
Escenario: Destino visible
  Dado un Token de IA de "ana" con alcance "Fotos" y read
  Y un Destino del portátil de "ana" con la raíz "Fotos"
  Cuando llama a list_export_targets
  Entonces lo recibe con su estado y su último resultado

Escenario: lanzar
  Cuando llama a run_export de ese Destino
  Entonces se marca runRequested con requestedVia Mcp y se audita mcp.tool.called

Escenario: permiso denegado, raíz fuera del alcance
  Dado un Destino con raíces "Fotos" y "Documentos" y un Token solo con "Fotos"
  Cuando llama a run_export
  Entonces target_not_found

Escenario: permiso denegado, Destino del servidor
  Dado un Token de IA del superadmin con alcance amplio
  Cuando llama a list_export_targets
  Entonces no aparece ningún Destino del servidor

Escenario: error, export en curso
  Cuando llama a run_export con una Ejecución activa
  Entonces export_run_active
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de visibilidad (dueño, alcance, `read`, servidor, otro usuario) |
| Contrato MCP | Tools con el cliente del SDK (0295) |

## Notas de diseño
- Sin *override* del perfil desde MCP (decisión del agente).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

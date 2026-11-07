---
id: 0170
titulo: Consultar Ejecuciones e informes desde la PWA y cancelarlas
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0013, ADR-0025, ADR-0027]
depende_de: [0127, 0169]
estado: pendiente
---

## Contexto
E4 dejó la lectura de Ejecuciones, informes y estado del Dispositivo, y la cancelación por el propietario y por el superadmin (0127, Q82); el admin gestor lee pero no cancela (`403 run_not_manageable`). Ver [pwa.md §9](../../docs/modules/pwa.md#9-backup-jobs-ejecuciones-y-borrados-masivos).

## Alcance
- `/jobs/:jobId`: detalle del Job con el estado del Dispositivo (`GET /api/backup/devices/{deviceId}/status`), aviso de atrasado y lista paginada de Ejecuciones (`GET /api/backup/jobs/{id}/runs`) con estado, fechas, contadores y `endReason` traducido.
- `/runs/:runId`: informe con `stats` (incluido `deletionPending`), lista de incidencias (`GET /api/backup/runs/{id}/issues`, rutas del servidor, sin `clientPath`, marca de `truncated`) y las incidencias `client_*` del agente traducidas (incluida `client_source_not_found`).
- «Cancelar Ejecución» en una activa: propietario y superadmin, con confirmación; el admin gestor ve el botón desactivado con «Solo el propietario o el superadmin» y, si llega `403 run_not_manageable`, ese texto.

## Fuera de alcance
- Borrados masivos (0171). Avisos de fin de Ejecución (E9).

## Criterios de aceptación
```gherkin
Escenario: informe con incidencias
  Dado una Ejecución completed_with_errors con 2 incidencias y una client_source_not_found
  Cuando "lucia" abre su informe
  Entonces ve los contadores, las dos incidencias con su ruta del servidor y "No se encontró el origen «Docs» en el equipo"

Escenario: el propietario cancela una Ejecución activa
  Dado una Ejecución uploading del "Portátil" de "lucia"
  Cuando "lucia" la cancela y confirma
  Entonces la Ejecución pasa a cancelada con su motivo

Escenario: error, la Ejecución terminó entre medias
  Dado una Ejecución que termina justo antes de que "lucia" confirme la cancelación
  Cuando confirma
  Entonces ve el mensaje de run_not_active y el estado se recarga

Escenario: permiso denegado, el admin gestor no cancela
  Dado "marta" (admin) que gestiona a "lucia"
  Cuando abre la Ejecución activa de "lucia"
  Entonces ve el informe sin clientPath y el botón de cancelar desactivado; una llamada directa responde 403 run_not_manageable

Escenario: el superadmin cancela una Ejecución ajena
  Dado el superadmin en la Ejecución activa de "lucia"
  Cuando la cancela
  Entonces queda cancelada con el motivo "cancelada por el superadmin"

Escenario: accesibilidad
  Dado el informe de una Ejecución
  Cuando se recorre con el teclado
  Entonces axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Traducción de estados, `endReason` e incidencias; visibilidad del botón por rol |
| E2E (Playwright) | Los escenarios con Ejecuciones creadas por un agente simulado por HTTP |

## Notas de diseño
- Sin decisiones nuevas: usa la API de E4.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

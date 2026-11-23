---
id: 0396
titulo: Cubrir la auditoría de E10
epica: E10 Export a disco externo
tipo: test
tamaño: S
adrs: [ADR-0019, ADR-0007]
depende_de: [0090, 0372, 0377, 0385]
estado: pendiente
---

## Contexto
Decisión del usuario: auditoría de cada export. Catálogo en [replication.md §12.2](../../docs/modules/replication.md#122-catálogo-de-auditoría-replicationauditactions).

## Alcance
- Test que recorre cada caso de uso y comprueba su entrada: `replication.target.*`, `replication.export.started`/`.finished`/`.cancelled`, `replication.export.content_read` (agregada), `replication.access.denied` (agregada), `replication.target.marker_mismatch`, `replication.restore.*`, `identity.restore.reset`, `approvals.restore.reset` y la reautenticación `export_dump`.
- Contexto de auditoría (`approvalId`, `client`) en lo que se pide por MCP o aprobación.
- Consulta de la auditoría por rol (0090): el admin ve las de sus Espacios y usuarios asignados; el superadmin, todas.
- Ninguna entrada contiene rutas locales del PC, secretos ni contenido.

## Fuera de alcance
- Nada nuevo en Audit.

## Criterios de aceptación
```gherkin
Escenario: cada export auditado
  Cuando termina una Ejecución del servidor
  Entonces hay una entrada started y una finished con el perfil, los recuentos y dbDump

Escenario: descargas agregadas
  Cuando el agente descarga 500 ficheros en una Ejecución
  Entonces hay una sola entrada content_read con count = 500 por ventana

Escenario: permiso denegado, auditado
  Cuando un agente pide contenido fuera de su inventario
  Entonces se audita replication.access.denied

Escenario: error, sin rutas del PC
  Cuando se revisan todas las entradas de E10
  Entonces ninguna contiene la letra de unidad ni el punto de montaje del disco del PC
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Catálogo completo con PostgreSQL |

## Notas de diseño
- Como las coberturas de auditoría de épicas anteriores (0216, 0298, 0344).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

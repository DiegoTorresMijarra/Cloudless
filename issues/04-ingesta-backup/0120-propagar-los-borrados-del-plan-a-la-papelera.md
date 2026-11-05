---
id: 0120
titulo: Propagar los borrados del plan a la papelera
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0013, ADR-0021]
depende_de: [0119]
estado: pendiente
---

## Contexto
Decisiones del usuario: con `DeleteMode = propagate`, el agente envía una **lista explícita** de rutas borradas dentro del plan; solo van a la papelera Nodos `File` bajo `DeviceRoot/<Origen>` del Job; los renombrados no se detectan (la ruta antigua sigue el `DeleteMode`). Ver [backup.md §2.6](../../docs/modules/backup.md#26-borrados-y-borrados-masivos), [§6.6](../../docs/modules/backup.md#66-fase-de-enlaces-y-borrados) (paso 3) y [§6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C8, C13).

## Alcance
- En la fase `Linking`, después de los enlaces y antes de activar las subidas: resolución de las rutas borradas aceptadas con `GetCurrentFilesAsync` desde el Nodo de cada origen.
- Solo si la instantánea **y** el Job actual tienen `DeleteMode = propagate` (si el Job pasó a `keep`, las entradas quedan `ignored_keep_mode`).
- `TrashFileUnderAsync(principal del Dispositivo, fileNodeId, origen)`: `Trashed` → `trashed`; `NotFound` o `Missing` → `not_found` (no es error); `NotAFile` → aviso `not_a_file`; `OutsideAncestor` → aviso `outside_source`; `Denied` → error `denied`; `Busy` → se reintenta en la siguiente vuelta del cierre.
- Mismo presupuesto de tiempo y *lease* que los enlaces (0114).
- `Stats.deleted` y `Stats.deletionNotFound`, y sus incidencias, en el informe de 0119.
- Los borrados con la misma clave que un fichero del plan ya llegan como `ignored_conflicts_with_file` desde 0112 y no se aplican (N10).

## Fuera de alcance
- Umbral de borrado masivo y confirmación del usuario (0121).

## Criterios de aceptación
```gherkin
Escenario: borrado propagado
  Dado un Job con propagate, "DCIM/old.jpg" respaldado y un plan con su borrado aceptado
  Cuando el agente cierra el plan y repite hasta phase uploading
  Entonces "DCIM/old.jpg" está en la papelera (storage.node.trashed con el Dispositivo como principal) y al completar la Ejecución stats.deleted es 1

Escenario: renombrado en el origen
  Dado "DCIM/a.jpg" respaldado y un plan con "DCIM/b.jpg" (mismo hash, link) y el borrado de "DCIM/a.jpg"
  Cuando se procesa el plan
  Entonces existe "DCIM/b.jpg" con una Versión de ese Blob y "DCIM/a.jpg" está en la papelera

Escenario: ruta que ya no existe
  Dado un borrado de "DCIM/nunca.jpg" sin Nodo
  Cuando se procesa
  Entonces la entrada queda not_found y la Ejecución no la cuenta como error

Escenario: el Job pasó a keep durante la Ejecución
  Dado una Ejecución abierta con propagate y el Job editado a keep con PUT /api/backup/jobs/{id} antes del cierre
  Cuando se procesa el plan
  Entonces no se borra nada y las entradas quedan ignored_keep_mode

Escenario: error, el usuario movió el fichero fuera del origen
  Dado el borrado de "DCIM/x.jpg" y el usuario que lo mueve a "Otros" con PATCH /api/nodes/{id} antes del cierre
  Cuando se procesa
  Entonces "x.jpg" sigue activo en "Otros" y la entrada queda con el aviso outside_source

Escenario: una carpeta no se borra
  Dado el borrado de "DCIM/2026", que es una carpeta
  Cuando se procesa
  Entonces la carpeta sigue activa y la entrada queda con el aviso not_a_file

Escenario: permiso denegado, el usuario no tiene delete en el destino compartido
  Dado un Job con destino "Familia/Copias", la ACE de "lucia" con read, write y backup.manage pero sin delete, y un borrado aceptado
  Cuando se procesa
  Entonces el File sigue activo, la entrada queda con error denied y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Resolución y aplicación de borrados con fakes: cada resultado, `keep` en el Job actual |
| Integración | PostgreSQL + Storage: borrado propagado, renombrado, movimiento concurrente del usuario (C8), commit concurrente del mismo `File` |

## Notas de diseño
- Los borrados se aplican en la fase de enlaces, antes de las subidas (decisión local, backup.md §6.6): si una ruta está a la vez como fichero y como borrado en el mismo plan, gana el fichero y el borrado queda `ignored_conflicts_with_file` (0112, N10).
- Todo lo borrado queda en la papelera, recuperable durante `TrashDays`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

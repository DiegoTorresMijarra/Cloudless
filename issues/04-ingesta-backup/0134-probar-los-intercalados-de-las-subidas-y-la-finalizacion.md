---
id: 0134
titulo: Probar los intercalados de concurrencia de las subidas y la finalización
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: M
adrs: [ADR-0004, ADR-0012, ADR-0013, ADR-0017]
depende_de: [0118, 0120, 0122, 0123, 0124]
estado: pendiente
---

## Contexto
Segunda parte de los intercalados de [backup.md §6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) e [ingest.md §6.5](../../docs/modules/ingest.md#65-intercalados-de-concurrencia), separada de 0130 en la segunda revisión del PR #9 (R12). Cubre las **subidas y la finalización**, donde están los riesgos de pérdida de datos: Versiones confirmadas tras el fin de la Ejecución, el GC, los borrados propagados, la revocación y los finalizadores que compiten.

## Alcance
- Ganchos de pausa (solo en el harness de tests) en los puntos de backup.md §6.6–§6.9 e ingest.md §6.4.
- Intercalados por HTTP con `WebApplicationFactory` + PostgreSQL + FileSystem y el cliente tus de pruebas (0115):
  - subida que termina antes y después del `Abandoned` (C6);
  - hash recalculado frente al GC con `Pending` y `Deleting` (C7);
  - borrado propagado frente a una subida tardía del mismo `File` (C8);
  - Dispositivo revocado a mitad de una subida (C9);
  - Job editado a `keep` o borrado durante la Ejecución (C13);
  - origen enviado a la papelera durante la fase de enlaces (C14);
  - último `PATCH` frente a `finalize` (I1) y *lease* vencido sustituido por otro finalizador (N13).
- Propiedades comprobadas al final de cada caso: ninguna Versión confirmada se pierde (o está activa o en la papelera); la cuota nunca se supera (salvo las partes reservadas de Q80); no queda staging sin subida viva tras una pasada de 0124; ninguna respuesta `500`.

## Fuera de alcance
- Intercalados del plan (0130). Seguridad y abuso (0133).

## Criterios de aceptación
```gherkin
Escenario: subida que termina después del Abandoned (C6)
  Dado una subida con la finalización pausada antes del alta y la Ejecución pasada a Abandoned por AbandonInactiveRuns
  Cuando la finalización continúa
  Entonces o no hay Versión y la subida queda Cancelled, o hay Versión válida contada en lateCommits; ningún contador queda por encima de la cuota

Escenario: hash recalculado frente al GC (C7)
  Dado una subida completa cuyo Blob pasa a Deleting antes de StoreBlobAsync (forzado desde el harness)
  Cuando se finaliza y después se reintenta con POST /api/uploads/{uploadId}/finalize cuando el GC termina
  Entonces la primera respuesta es 503 blob_unavailable con el staging conservado y el reintento crea la Versión

Escenario: borrado propagado frente a una subida del mismo File (C8)
  Dado "DCIM/a.jpg" respaldado, una subida tardía de "DCIM/a.jpg" de una Ejecución anterior pausada antes del alta, y una Ejecución nueva que propaga su borrado
  Cuando ambas terminan en cualquier orden
  Entonces la Versión nueva existe activa o en la papelera y ninguna se pierde

Escenario: error, el origen va a la papelera durante los enlaces (C14)
  Dado una fase de enlaces pausada tras el primer lote interno y "DCIM" enviada a la papelera con DELETE /api/nodes/{id}
  Cuando la fase continúa
  Entonces las entradas restantes quedan con error node_in_trash y ningún Nodo activo queda bajo "DCIM"

Escenario: finalizador sustituido (N13)
  Dado una finalización pausada tras el hash hasta que vence su lease y otro finalize la retoma
  Cuando la primera continúa
  Entonces su registro final no afecta a ninguna fila, no borra el staging y existe una sola Versión

Escenario: permiso denegado, revocación a mitad de una subida (C9)
  Dado una subida con el último PATCH pausado antes del alta y el "Móvil" revocado con POST /api/devices/{id}/revoke
  Cuando la finalización continúa
  Entonces no se crea la Versión y el siguiente PATCH del Dispositivo responde 401
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Intercalados explícitos de subidas y finalización por HTTP (`tests/Integration`) |

## Notas de diseño
- Un intercalado que falle no se cierra «ajustando el test»: se corrige el issue que lo implementa y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

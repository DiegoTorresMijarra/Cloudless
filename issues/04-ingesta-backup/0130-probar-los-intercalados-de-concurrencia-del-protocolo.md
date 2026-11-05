---
id: 0130
titulo: Probar los intercalados de concurrencia del protocolo de backup
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: M
adrs: [ADR-0012, ADR-0013, ADR-0017]
depende_de: [0118, 0120, 0122, 0123, 0124]
estado: pendiente
---

## Contexto
Los riesgos que fueron bloqueantes en E1–E3 son concurrencia, pérdida de datos y escalada de privilegios. [backup.md §6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) razona los intercalados C1–C16 e [ingest.md §6.5](../../docs/modules/ingest.md#65-intercalados-de-concurrencia) los I1–I8. Este issue reproduce de forma explícita, con ganchos de pausa y contra el servidor completo por HTTP, los de **concurrencia y pérdida de datos**. Los de seguridad y abuso (C10–C12) están en 0133: la revisión del PR #9 dividió el issue original, que era L (N16).

## Alcance
- Ganchos de pausa (solo en el harness de tests) en los puntos de backup.md §6.4–§6.9 e ingest.md §6.4.
- Intercalados por HTTP con `WebApplicationFactory` + PostgreSQL + FileSystem y el cliente tus de pruebas:
  - dos aperturas del mismo Job (C5);
  - lote nuevo frente al cierre (C4) y lote duplicado que llega tarde tras ser aceptado (C4 con C16, revisión del PR #9, B2);
  - mismo lote dos veces a la vez (C16) y dos lotes distintos con la misma clave normalizada (N7);
  - cierre repetido tras caída (C3);
  - subida que termina antes y después del `Abandoned` (C6);
  - hash recalculado frente al GC con `Pending` y `Deleting` (C7);
  - borrado propagado frente a una subida tardía del mismo `File` (C8);
  - Dispositivo revocado a mitad de una subida (C9);
  - Job editado a `keep` o borrado durante la Ejecución (C13);
  - origen enviado a la papelera durante la fase de enlaces (C14);
  - último `PATCH` frente a `finalize` (I1) y *lease* vencido sustituido por otro finalizador (N13).
- Propiedades comprobadas al final de cada caso: ninguna Versión confirmada se pierde (o está activa o en la papelera); ninguna subida de un lote aceptado queda cancelada; ninguna respuesta `500`; la cuota nunca se supera (salvo las partes reservadas de Q80); no queda staging sin subida viva tras una pasada de 0124.

## Fuera de alcance
- Seguridad y abuso (0133). Propiedades de la reserva frente al GC con secuencias aleatorias (0129).

## Criterios de aceptación
```gherkin
Escenario: dos Ejecuciones del mismo Job en carrera (C5)
  Dado el Job "Cámara" sin Ejecución activa
  Cuando dos POST /api/backup/runs llegan a la vez
  Entonces existe una sola Ejecución activa y ambas respuestas la devuelven

Escenario: un lote duplicado que llega tarde no cancela nada (B2)
  Dado el lote B1 aceptado con 3 entradas upload y una copia de B1 pausada antes de guardarse (gancho), y el plan cerrado entre medias con POST /api/backup/runs/{id}/plan/close
  Cuando la copia continúa
  Entonces recibe la respuesta guardada de B1, las 3 subidas siguen Ready y se pueden subir

Escenario: error, dos lotes distintos con la misma clave (N7)
  Dado los lotes B2 con "DCIM/a.jpg" y B3 con "DCIM/A.JPG" que clasifican a la vez
  Cuando ambos se guardan
  Entonces uno acepta su entrada y el otro recibe name_conflict para ella; ninguna respuesta es 500 y solo se cancela la subida de la entrada rechazada

Escenario: subida que termina después del Abandoned (C6)
  Dado una subida con la finalización pausada antes del alta y la Ejecución pasada a Abandoned por AbandonInactiveRuns
  Cuando la finalización continúa
  Entonces o no hay Versión y la subida queda Cancelled, o hay Versión válida contada en lateCommits; ningún contador queda por encima de la cuota

Escenario: borrado propagado frente a una subida del mismo File (C8)
  Dado "DCIM/a.jpg" respaldado, una subida tardía de "DCIM/a.jpg" de una Ejecución anterior pausada antes del alta, y una Ejecución nueva que propaga su borrado
  Cuando ambas terminan en cualquier orden
  Entonces la Versión nueva existe activa o en la papelera y ninguna se pierde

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
| Integración | Intercalados explícitos por HTTP (`tests/Integration`) |

## Notas de diseño
- Un intercalado que falle no se cierra «ajustando el test»: se corrige el issue que lo implementa y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

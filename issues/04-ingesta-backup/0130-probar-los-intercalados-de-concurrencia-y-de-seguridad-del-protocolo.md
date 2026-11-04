---
id: 0130
titulo: Probar los intercalados de concurrencia y de seguridad del protocolo de backup
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: M
adrs: [ADR-0007, ADR-0012, ADR-0013, ADR-0017]
depende_de: [0118, 0120, 0122, 0123, 0124, 0126]
estado: pendiente
---

## Contexto
Los riesgos que fueron bloqueantes en E1–E3 son concurrencia, pérdida de datos y escalada de privilegios. [backup.md §6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) razona los intercalados C1–C16 e [ingest.md §6.5](../../docs/modules/ingest.md#65-intercalados-de-concurrencia) los I1–I8. Este issue los reproduce de forma explícita, con ganchos de pausa, contra el servidor completo por HTTP, y prueba los intentos de escapar del `DeviceRoot`.

## Alcance
- Ganchos de pausa (solo en el harness de tests) en los puntos de backup.md §6.4–§6.9 e ingest.md §6.4.
- Intercalados por HTTP con `WebApplicationFactory` + PostgreSQL + FileSystem y el cliente tus de pruebas: dos aperturas del mismo Job (C5); lote reenviado y lote nuevo frente al cierre (C4); el mismo lote enviado dos veces a la vez (C16); cierre repetido tras caída (C3); subida que termina antes y después del `Abandoned` (C6); hash recalculado frente al GC con `Pending` y `Deleting` (C7); borrado propagado frente a una subida tardía del mismo `File` (C8); Dispositivo revocado a mitad de una subida (C9); Job editado a `keep` o borrado durante la Ejecución (C13); origen enviado a la papelera durante la fase de enlaces (C14); último `PATCH` frente a `finalize` (I1).
- Seguridad (C10–C12): rutas con `..`, `.`, segmentos vacíos, `\`, variantes NFC/NFD y de mayúsculas, nombres con caracteres de control; `uploadId`, `tusId`, `runId`, `entryId` y `jobId` de otro Dispositivo; Sesión `Device`, Token y Sesión `OAuthClient` contra la gestión de Jobs; muchas subidas a la vez con el staging casi lleno.
- Propiedades comprobadas al final de cada caso: ninguna Versión confirmada se pierde (o está activa o en la papelera); ningún Nodo se crea fuera de los `DeviceRoot` del Dispositivo; ninguna respuesta `500`; la cuota nunca se supera (salvo las partes reservadas de Q80); no queda staging sin subida viva tras una pasada de 0124.

## Fuera de alcance
- Propiedades de la reserva frente al GC con secuencias aleatorias (0129).

## Criterios de aceptación
```gherkin
Escenario: dos Ejecuciones del mismo Job en carrera (C5)
  Dado el Job "Cámara" sin Ejecución activa
  Cuando dos POST /api/backup/runs llegan a la vez
  Entonces existe una sola Ejecución activa y ambas respuestas la devuelven

Escenario: subida que termina después del Abandoned (C6)
  Dado una subida con la finalización pausada antes del alta y la Ejecución pasada a Abandoned por AbandonInactiveRuns
  Cuando la finalización continúa
  Entonces o no hay Versión y la subida queda Cancelled, o hay Versión válida contada en lateCommits; ningún contador queda por encima de la cuota

Escenario: borrado propagado frente a una subida del mismo File (C8)
  Dado "DCIM/a.jpg" respaldado, una subida tardía de "DCIM/a.jpg" de una Ejecución anterior pausada antes del alta, y una Ejecución nueva que propaga su borrado
  Cuando ambas terminan en cualquier orden
  Entonces la Versión nueva existe activa o en la papelera y ninguna se pierde

Escenario: error, escapar del DeviceRoot con la ruta
  Dado el "Móvil" con una Ejecución en Planning
  Cuando envía entradas con "../../Familia/x.jpg", "a/./b.jpg", "a\\..\\b.jpg" y "café.jpg" en NFD junto a "café.jpg" en NFC
  Entonces las dos primeras quedan con error invalid_path, "a\\..\\b.jpg" es un único nombre literal (E2 admite "\") que se guarda bajo "DCIM", la NFD queda name_conflict, y no se crea ningún Nodo fuera de "DCIM"

Escenario: permiso denegado, identificadores de otro Dispositivo
  Dado una Ejecución y una subida del "PC" de "lucia"
  Cuando el "Móvil" usa su runId, su entryId, su uploadId y su tusId en cada endpoint
  Entonces todas las respuestas son 404 y se audita backup.access.denied o ingest.access.denied

Escenario: permiso denegado, credenciales que no pueden gestionar Jobs (C11)
  Dado una Sesión Device, un Token y una Sesión OAuthClient de "lucia"
  Cuando llaman a POST /api/backup/jobs y a PUT /api/backup/jobs/{id}
  Entonces todas responden 403 interactive_session_required

Escenario: denegación de servicio por staging (C12)
  Dado un staging de pruebas al borde de StagingMinFreeBytes y dos Dispositivos subiendo
  Cuando ambos crean recursos y envían PATCH a la vez
  Entonces los que no caben reciben 503 staging_full o 429, ninguno recibe 500 y el espacio libre nunca baja del mínimo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Intercalados explícitos y casos de seguridad por HTTP (`tests/Integration`) |

## Notas de diseño
- Un intercalado que falle no se cierra «ajustando el test»: se corrige el issue que lo implementa y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

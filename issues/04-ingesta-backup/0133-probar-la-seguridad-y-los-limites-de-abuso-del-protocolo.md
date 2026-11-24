---
id: 0133
titulo: Probar la seguridad y los límites de abuso del protocolo de backup
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: M
adrs: [ADR-0007, ADR-0012, ADR-0013, ADR-0017, ADR-0023]
depende_de: [0117, 0123, 0126]
estado: pendiente
---

## Contexto
Segunda mitad del issue 0130 original, dividido en la revisión del PR #9 porque era L (N16). Cubre los intercalados de **seguridad y abuso** de [backup.md §6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) (C10–C12) y las amenazas de [backup.md §10](../../docs/modules/backup.md#10-seguridad) e [ingest.md §9](../../docs/modules/ingest.md#9-seguridad): escapar del `DeviceRoot`, usar identificadores ajenos, gestionar Jobs sin sesión interactiva y agotar el staging o los límites de peticiones.

## Alcance
- Rutas con `..`, `.`, segmentos vacíos, `\`, variantes NFC/NFD y de mayúsculas y nombres con caracteres de control.
- `uploadId`, `tusId`, `runId`, `entryId` y `jobId` de otro Dispositivo en cada endpoint del protocolo y de tus.
- Sesión `Device`, Token y Sesión `OAuthClient` contra la gestión de Jobs (C11); un admin con base `AdminAssignment` que intenta un Job que su Dispositivo no podría ejecutar (N5).
- Abuso: muchas creaciones de subidas a la vez con el staging casi lleno (reserva en el staging global, N11); aperturas simultáneas de Ejecuciones de Jobs distintos frente al límite diario (N12); límites de peticiones de protocolo y de tus (Q76); una Ejecución que solo hace lecturas no se mantiene viva (Q82).
- Propiedades al final de cada caso: ningún Nodo fuera de los `DeviceRoot` del Dispositivo; ninguna respuesta `500`; el staging comprometido nunca supera el espacio disponible menos `StagingMinFreeBytes`.

## Fuera de alcance
- Intercalados de concurrencia y pérdida de datos (0130, plan, y 0134, subidas y finalización).

## Criterios de aceptación
```gherkin
Escenario: error, escapar del DeviceRoot con la ruta (C10)
  Dado el "Móvil" con una Ejecución en Planning
  Cuando envía entradas con "../../Familia/x.jpg", "a/./b.jpg", "a\\..\\b.jpg" y "café.jpg" en NFD junto a "café.jpg" en NFC
  Entonces las dos primeras quedan con error invalid_path, "a\\..\\b.jpg" es un único nombre literal (E2 admite "\") que se guarda bajo "DCIM", la NFD queda name_conflict, y no se crea ningún Nodo fuera de "DCIM"

Escenario: permiso denegado, identificadores de otro Dispositivo
  Dado una Ejecución y una subida del "PC" de "lucia"
  Cuando el "Móvil" usa su runId, su entryId, su uploadId y su tusId en POST /api/backup/runs/{id}/manifest, POST /api/backup/runs/{id}/replans, GET /api/uploads/{uploadId} y PATCH /uploads/{tusId}
  Entonces todas las respuestas son 404 y se audita backup.access.denied o ingest.access.denied

Escenario: permiso denegado, credenciales que no pueden gestionar Jobs (C11)
  Dado una Sesión Device, un Token y una Sesión OAuthClient de "lucia"
  Cuando llaman a POST /api/backup/jobs y a PUT /api/backup/jobs/{id}
  Entonces la Sesión Device recibe 403 session_kind_not_allowed y el Token y la Sesión OAuthClient, 403 interactive_session_required

Escenario: denegación de servicio por staging (C12, N11)
  Dado un staging de pruebas con espacio para StagingMinFreeBytes más 3 GiB y dos Dispositivos que crean a la vez subidas de 2 GiB cada uno
  Cuando ambos crean recursos y envían PATCH
  Entonces como mucho una creación se admite, las demás reciben 503 staging_full, ninguna recibe 500 y el espacio libre nunca baja del mínimo

Escenario: límite diario atómico (N12)
  Dado el "Móvil" con 9 Ejecuciones creadas en las últimas 24 h y dos Jobs sin Ejecución activa
  Cuando abre a la vez una Ejecución de cada Job con POST /api/backup/runs
  Entonces una responde 201 y la otra 429 run_limit_exceeded

Escenario: una Ejecución que solo lee no se mantiene viva (Q82)
  Dado una Ejecución en Uploading sin progreso desde hace 7 h y un agente que consulta GET /api/backup/runs/{id} cada minuto
  Cuando corre AbandonInactiveRuns
  Entonces la Ejecución queda Abandoned y su reserva se libera
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Casos de seguridad y abuso por HTTP (`tests/Integration`) |

## Notas de diseño
- Un caso que falle no se cierra «ajustando el test»: se corrige el issue que lo implementa y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

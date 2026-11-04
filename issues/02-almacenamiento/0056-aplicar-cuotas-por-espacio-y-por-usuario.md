---
id: 0056
titulo: Aplicar cuotas por Espacio y por usuario con aviso al 80 % y bloqueo al 100 %
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007]
depende_de: [0055]
estado: pendiente
---

## Contexto
Decisión del usuario (Q3): tamaño lógico, todas las Versiones y la papelera cuentan, aviso al 80 % y bloqueo al 100 %, cuotas por Espacio y por usuario; retención y papelera liberan cuota. Ver [storage.md §2.6 y §6.6](../../docs/modules/storage.md#26-cuotas-y-uso).

## Alcance
- Comprobación atómica de ambas cuotas en `CommitVersion` (`TryAddAsync`); `QuotaExceeded(scope)` deshace la transacción.
- Umbrales con `WarnedThreshold` (storage.md §2.6): `QuotaThresholdReached(80)` al cruzar el 80 %; `QuotaThresholdReached(100)` una vez, al llenar exactamente la cuota o al rechazar la primera Versión por `quota_exceeded`.
- Delta neto en el reemplazo con el versionado desactivado (Espacio siempre; usuario solo si el autor es el mismo; si no, resta a su autor y suma al que sube).
- Al rechazar por cuota, `WarnedThreshold = 100` se guarda en una transacción aparte tras deshacer el alta, con actualización condicional para avisar una sola vez aunque haya rechazos concurrentes.
- `GetMyStorage` (`GET /api/me/storage`), `GetUserStorage` (`GET /api/admin/users/{id}/storage`), `SetUserQuota` (`PUT /api/admin/users/{id}/quota`).
- `RecomputeUsage` como caso de uso (su programación llega con 0060); auditoría `storage.usage.drift_corrected`.
- Auditoría `storage.quota.changed` y `storage.quota.exceeded`.
- `IStorageQueries.GetUserStorageSummaryAsync`.

## Fuera de alcance
- Avisos al usuario (E9). Respuesta `quota_exceeded` en el manifiesto (E4).

## Criterios de aceptación
```gherkin
Escenario: Versión rechazada por la cuota del Espacio
  Dado el Espacio "Familia" con cuota 1 GB y 950 MB usados
  Cuando se confirma una Versión de 100 MB
  Entonces el resultado es QuotaExceeded(space), no se crea nada y se audita storage.quota.exceeded

Escenario: Versión rechazada por la cuota del usuario
  Dado "lucia" con UserQuota de 500 MB y 480 MB subidos en varios Espacios
  Cuando sube 30 MB a un Espacio sin cuota
  Entonces el resultado es QuotaExceeded(user)

Escenario: aviso al 80 %
  Dado un Espacio con cuota 100 MB y 70 MB usados
  Cuando se confirma una Versión de 15 MB
  Entonces se crea y se publica QuotaThresholdReached con 80, y una segunda Versión de 1 MB no lo vuelve a publicar

Escenario: la papelera cuenta
  Dado un File de 10 MB en estado Trashed (enviado con INodeRepository.TrashSubtreeAsync desde el harness, la papelera por API llega en 0061)
  Cuando se consulta GET /api/me/storage
  Entonces el uso incluye esos 10 MB

Escenario: el superadmin fija la cuota de un usuario
  Dado el superadmin
  Cuando llama a PUT /api/admin/users/{id}/quota con 2 GB para "lucia"
  Entonces responde 204 y se audita storage.quota.changed con el valor anterior y el nuevo

Escenario: un admin intenta fijar la cuota de otro admin
  Dado un admin y otro usuario admin
  Cuando llama a PUT /api/admin/users/{id}/quota
  Entonces responde 403 user_not_manageable y se audita storage.access.denied

Escenario: un user intenta fijar cuotas
  Dado "lucia" con rol user
  Cuando llama a PUT /api/spaces/{id}/quota de su propio Espacio
  Entonces responde 403 space_not_manageable

Escenario: cuota por debajo del uso
  Dado un Espacio con 800 MB usados
  Cuando el superadmin fija la cuota en 500 MB
  Entonces responde 204, se puede seguir leyendo y cualquier Versión nueva es QuotaExceeded

Escenario: deriva corregida
  Dado un contador alterado a mano en la base
  Cuando se ejecuta RecomputeUsage
  Entonces el contador vuelve a la suma real y se audita storage.usage.drift_corrected

Escenario: aviso del 100 % al rechazar
  Dado un Espacio con cuota 100 MB, 95 MB usados y el aviso del 80 % ya emitido
  Cuando se rechazan dos Versiones de 10 MB por cuota
  Entonces se publica QuotaThresholdReached con 100 una sola vez

Escenario: reemplazo sin versionado con la cuota llena
  Dado un Espacio con el versionado desactivado, cuota 100 MB, 100 MB usados y "doc.txt" de 10 MB
  Cuando se confirma una versión nueva de "doc.txt" de 10 MB
  Entonces se crea y el uso sigue en 100 MB

Escenario: rechazos concurrentes al 100 %
  Dado un Espacio lleno al 95 % con WarnedThreshold 80
  Cuando dos Versiones que no caben se rechazan a la vez
  Entonces WarnedThreshold queda en 100 y QuotaThresholdReached con 100 se publica exactamente una vez
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | (de 0042) aritmética y umbrales |
| Aplicación | Casos de uso con fakes: ambos ámbitos, umbrales, permisos y auditoría |
| Integración | Commits concurrentes al límite de la cuota con PostgreSQL; endpoints de cuota con principales reales |

## Notas de diseño
- `507 quota_exceeded` en la API (decisión local, storage.md §9.3).
- La cuota del Espacio personal: sin cuota propia (`QuotaBytes = null`), limitada por la cuota del usuario ([Q47](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

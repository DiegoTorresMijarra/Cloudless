---
id: 0072
titulo: Borrar definitivamente un usuario desactivado sin Espacios propios
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008, ADR-0004]
depende_de: [0068, 0069, 0070, 0071]
estado: pendiente
---

## Contexto
**Propuesta pendiente de decisión ([Q42](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); no se implementa hasta que el usuario la apruebe.**

Orquestación en Storage del borrado definitivo: comprueba que el usuario no tiene Espacios propios, libera sus datos de Storage y llama a la fachada de Identity de 0070. Propuesta por defecto: solo el superadmin, y solo usuarios desactivados sin Espacios propios. Ver [storage.md §6.11](../../docs/modules/storage.md#611-usuarios-desactivados-reacción-reasignación-y-borrado-definitivo).

## Alcance
- Caso de uso `PurgeUser` en Storage (`DELETE /api/admin/users/{id}` con `confirmUserName`), solo `superadmin` con sesión interactiva.
- Requisitos: usuario `Deactivated` (`409 user_not_deactivated`) o ya `Purged` (idempotencia: si Identity completó la lápida y se perdió la respuesta, repetir la petición termina la limpieza de Storage y responde `204`; en ese caso no se exige `confirmUserName`, porque el nombre ya se ha liberado), sin Espacios propios activos ni en eliminación (`409 user_owns_spaces`), confirmación igual a su `UserName` (`400 confirmation_mismatch`).
- Storage borra `UserQuota` y `UsageCounter(User)`; las Versiones conservan `UploadedByUserId`.
- Después llama a `IIdentityUserLifecycle.PurgeUserAsync` (0070). Idempotente: repetir la petición completa un borrado a medias.
- Auditoría `storage.user.purged`; amplía el test de cobertura de auditoría de 0071 con este endpoint.

## Fuera de alcance
- La parte de Identity (0070). Exportar los datos del usuario antes de borrarlo (no está en los requisitos).

## Criterios de aceptación
```gherkin
Escenario: borrado definitivo
  Dado "lucia" desactivada, sin Espacios propios tras reasignarlos
  Cuando el superadmin llama a DELETE /api/admin/users/{id} con confirmUserName "lucia"
  Entonces responde 204, Identity conserva solo la lápida, su UserQuota desaparece y se audita storage.user.purged e identity.user.purged

Escenario: la autoría sobrevive
  Dado Versiones subidas por "lucia" en un Espacio de "pablo"
  Cuando se borra a "lucia"
  Entonces las Versiones siguen existiendo y GET /api/nodes/{id}/versions muestra su DisplayName como usuario eliminado

Escenario: usuario con Espacios
  Dado "lucia" desactivada que aún es propietaria de "Viajes"
  Cuando se intenta borrarla
  Entonces responde 409 user_owns_spaces y nada cambia

Escenario: la reconciliación no recrea el Espacio personal
  Dado "lucia" desactivada cuyo Espacio personal se eliminó con 0068
  Cuando se ejecuta la reconciliación y después DELETE /api/admin/users/{id}
  Entonces el borrado responde 204

Escenario: usuario activo
  Dado "lucia" activa
  Cuando se intenta borrarla
  Entonces responde 409 user_not_deactivated

Escenario: confirmación incorrecta
  Dado "lucia" desactivada sin Espacios
  Cuando se envía confirmUserName "lucía"
  Entonces responde 400 confirmation_mismatch

Escenario: permiso denegado
  Dado un admin
  Cuando llama a DELETE /api/admin/users/{id} de un user desactivado
  Entonces responde 403 y se audita storage.access.denied

Escenario: fallo a mitad
  Dado un IIdentityUserLifecycle que falla tras el paso de Storage
  Cuando se repite la petición
  Entonces el borrado se completa sin errores

Escenario: respuesta perdida tras la lápida
  Dado "lucia" ya Purged en Identity porque la primera petición terminó pero se perdió su respuesta
  Cuando el superadmin repite DELETE /api/admin/users/{id}
  Entonces responde 204 y no queda UserQuota ni contador de "lucia"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Orquestación con fakes: orden, idempotencia, permisos, auditoría |
| Integración | Borrado real con PostgreSQL (esquemas `identity` y `storage`); autoría en el historial; cobertura de auditoría del endpoint |
| Arquitectura | Storage solo usa `Identity.Contracts` para el borrado |

## Notas de diseño
- Depende de 0071 solo para ampliar su test de cobertura de auditoría con este endpoint.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

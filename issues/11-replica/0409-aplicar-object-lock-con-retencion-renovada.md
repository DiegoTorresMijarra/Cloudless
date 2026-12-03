---
id: 0409
titulo: Aplicar Object Lock en modo Governance o Compliance con retención renovada y borrado por versión
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044]
depende_de: [0407]
estado: pendiente
---

## Contexto
Decisión del usuario: Object Lock opcional por Destino, desactivado por defecto; si el proveedor lo admite, la retención es igual a la papelera remota. En la revisión del PR #23 el usuario fijó `GOVERNANCE` por defecto y `COMPLIANCE` como opción avanzada con tope (U1), y que la función solo se ofrezca cuando la suite pase en verde (U2). Ver [replication-s3.md §11](../../docs/modules/replication-s3.md#11-papelera-remota-y-object-lock).

## Alcance
- Detección: versionado y configuración de Object Lock del contenedor (para el test de conexión de 0410).
- Con Object Lock: cada `PUT` (simple o multiparte) con el modo del Destino (`GOVERNANCE` o `COMPLIANCE`) y `RetainUntil = ahora + RemoteTrashDays + ObjectLockRenewSlack`, con el checksum que exige la API; se guardan `ProviderVersionId` y `RetainUntil`.
- Operación de renovación (`PutObjectRetention`) por objeto, con identificador de versión.
- Borrado por identificador de versión; un rechazo por retención vigente se informa como `retained` (reintentable más tarde), no como error. Nunca se usa la cabecera para saltarse la retención de `GOVERNANCE`.
- Reescritura de un objeto: la versión anterior se anota en `ReplicaStaleVersion` para borrarla al vencer.
- **Disponibilidad** (U2): constante `ObjectLockAvailable`, `false` mientras los casos de Object Lock de la suite (0411) no pasen en verde contra el motor de S1; con `false`, el descriptor publica `objectLockAvailable = false` y el dominio rechaza activarlo (`object_lock_unavailable`). No se añade ninguna imagen de pruebas nueva.

## Fuera de alcance
- Cuándo se renueva y se purga (0418). La reautenticación y la pantalla para activarlo (0413, 0437).

## Criterios de aceptación
```gherkin
Escenario: retención al subir en Governance
  Dado un Destino con Object Lock Governance y papelera remota de 30 días
  Cuando se sube un Blob
  Entonces el objeto tiene retención GOVERNANCE hasta ahora + 37 días

Escenario: retención en Compliance
  Dado un Destino con Object Lock Compliance y papelera de 60 días
  Cuando se sube un Blob
  Entonces el objeto tiene retención COMPLIANCE hasta ahora + 67 días

Escenario: borrado antes de tiempo
  Dado un objeto retenido
  Cuando se intenta borrar por versión
  Entonces el resultado es retained y el objeto sigue

Escenario: renovación
  Dado un objeto vivo con retención que vence en 3 días
  Cuando se renueva
  Entonces su retención pasa a ahora + 37 días

Escenario: sin Object Lock
  Dado un Destino sin Object Lock
  Cuando se sube un Blob
  Entonces no se envía ninguna cabecera de retención

Escenario: función no disponible
  Dado ObjectLockAvailable = false
  Cuando se intenta activar Object Lock en un Destino
  Entonces se rechaza con object_lock_unavailable

Escenario: motor sin Object Lock
  Dado el motor local sin soporte de Object Lock
  Cuando se ejecutan estos tests
  Entonces se omiten con Skip y el motivo explícito
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Contra el motor local si lo admite (a revisar con S1); si no, con un manejador HTTP de prueba que valida las cabeceras |

## Notas de diseño
- `GOVERNANCE` por defecto; `COMPLIANCE` con tope de 90 días (**propuesta local**, U1). La guía (0410) pide credenciales sin el permiso de saltarse la retención.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

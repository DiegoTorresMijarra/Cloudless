---
id: 0409
titulo: Aplicar Object Lock con retención igual a la papelera remota, renovación y borrado por versión
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044]
depende_de: [0407]
estado: pendiente
---

## Contexto
Decisión del usuario: Object Lock opcional por Destino, desactivado por defecto; si el proveedor lo admite, la retención inmutable es igual a la papelera remota. Ver [replication.md §18.11](../../docs/modules/replication.md#1811-papelera-remota-y-object-lock).

## Alcance
- Detección: versionado y configuración de Object Lock del contenedor (para el test de conexión de 0410).
- Con Object Lock: cada `PUT` (simple o multiparte) con modo `COMPLIANCE` y `RetainUntil = ahora + RemoteTrashDays + ObjectLockRenewSlack`; se guardan `ProviderVersionId` y `RetainUntil`.
- Operación de renovación (`PutObjectRetention`) por objeto, con identificador de versión.
- Borrado por identificador de versión; un rechazo por retención vigente se informa como `retained` (reintentable más tarde), no como error.
- Reescritura de un objeto: la versión anterior se anota en `ReplicaStaleVersion` para borrarla al vencer.

## Fuera de alcance
- Cuándo se renueva y se purga (0416).

## Criterios de aceptación
```gherkin
Escenario: retención al subir
  Dado un Destino con Object Lock y papelera remota de 30 días
  Cuando se sube un Blob
  Entonces el objeto tiene retención COMPLIANCE hasta ahora + 37 días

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
- `COMPLIANCE` y no `GOVERNANCE`: «inmutable» no debe poder saltarse con las credenciales del servidor (ADR-0044) **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

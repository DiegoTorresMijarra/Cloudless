---
id: 0405
titulo: Generar la clave maestra, protegerla y entregar el kit de recuperación una sola vez con confirmación
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0043, ADR-0014, ADR-0037, ADR-0025, ADR-0046]
depende_de: [0400, 0403, 0404]
estado: pendiente
---

## Contexto
Decisión del usuario: la clave maestra aleatoria del Destino se entrega una sola vez al superadmin como kit de recuperación (texto y QR), con confirmación de que la ha guardado, y en el servidor se guarda protegida. La revisión del PR #23 precisó la entrega (con el alta, para no pedir la contraseña dos veces), el grupo de confirmación, que no se escriba nada en el proveedor antes de confirmar, la redacción de logs y «Comprobar mi kit». Ver [replication-s3.md §8](../../docs/modules/replication-s3.md#8-cifrado-y-custodia-de-la-clave).

## Alcance
- Generación de 256 bits con `RandomNumberGenerator` al crear el Destino; `KeyId = 1`; `KeyCheck`.
- `IReplicaSecretStore` con Data Protection (propósito `DeviceCloud.Replication.TargetSecret.v1`): clave y credenciales en `ReplicationTargetSecret`; `LoadAsync` devuelve `Missing` o `Unreadable` sin excepción si falta la fila o el anillo no la descifra. Data Protection con `SetApplicationName("DeviceCloud")` fijo ([identity.md §18.3](../../docs/modules/identity.md#183-nombre-de-aplicación-fijo-de-data-protection)) y con el anillo cifrado en reposo con el certificado de la instalación (0022; [Q133](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), [ADR-0046](../../docs/adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)). Este issue no configura nada más: los tests de integración usan el certificado efímero de 0022. El robo de la base de datos lo prueba 0450, y el certificado perdido lo trata 0449.
- Kit en texto: Base32 de Crockford en 10 grupos de 5 y uno de 2, más el bloque de suma de control (CRC-32 truncado a 4 caracteres); el **grupo 10** es el de confirmación; comprobación, datos del Destino sin credenciales e instrucciones. QR con `dcrk1:<clave>:<targetId>:<comprobación>` en SVG con **`QRCoder`** (MIT, aprobado en [Q129](../../docs/research/04-handoff-especificador.md#preguntas-abiertas); licencia y versión comprobadas al fijarla), solo en `Replication.Infrastructure`.
- **Entrega con el alta**: la respuesta de `RegisterReplicaTarget` (`mode: new`, ya con prueba `replica_key`) lleva el kit, con `Cache-Control: no-store`. `IssueKit` (prueba `replica_key`, solo en `PendingKit`) **regenera la clave** y entrega el kit nuevo, nunca el anterior; la respuesta lleva el aviso «descarta el kit anterior».
- `ConfirmKit` (grupo 10, comparación en tiempo constante; 5 fallos → clave regenerada): pasa a `Active`. La escritura de `replica.json` y `keycheck` en el proveedor ocurre **en ese momento** y la conecta 0412 con el adaptador (este issue la deja detrás de un puerto); antes de confirmar no se escribe nada, así que al caducar `PendingKit` (24 h) o al regenerar no hay nada que limpiar en el proveedor.
- `CheckKit` (`kit/check`): dice si un kit corresponde al Destino comparando su comprobación con `KeyCheck`, en tiempo constante, como mucho `KitChecksPerHour` (5) por Destino (`429 too_many_kit_checks`); sin prueba; audita `replication.replica.kit.checked`.
- **Redacción**: los tipos con la clave o las credenciales tienen `ToString` redactado y el registro de peticiones excluye el cuerpo de todas las rutas que llevan el kit o credenciales (alta en cualquier modo, `kit`, `kit/confirm`, `kit/check`, `reconnect`, cambio de credenciales).
- Auditoría `replication.replica.kit.issued`, `.confirmed`, `.regenerated`, `.confirm_failed` y `.checked` con la comprobación de 8 hex.

## Fuera de alcance
- La pantalla (0438). El resto del alta del Destino (0412). La salida `--json` de la reconstrucción (0430).

## Criterios de aceptación
```gherkin
Escenario: kit en la respuesta del alta
  Dado el superadmin con una prueba replica_key para el draftId
  Cuando da de alta un Destino S3
  Entonces la respuesta trae el kit con no-store y no se ha pedido ninguna escritura al proveedor

Escenario: confirmación correcta
  Cuando escribe el grupo 10 de la clave
  Entonces el Destino pasa a Active, se pide la escritura del marcador y de keycheck, y el kit no se puede volver a pedir

Escenario: confirmación con el bloque de suma de control
  Cuando escribe el bloque CCCC en lugar del grupo 10
  Entonces 400 kit_confirmation_mismatch y se audita confirm_failed

Escenario: respuesta perdida
  Dado un Destino PendingKit cuya respuesta del alta se perdió
  Cuando el superadmin pide el kit con una prueba replica_key nueva
  Entonces recibe un kit con otra clave y el aviso de descartar el anterior

Escenario: el kit no confirmado caduca
  Dado un Destino PendingKit al que no se confirma el kit en 24 horas (PendingKitTimeout)
  Cuando corre el trabajo de caducidad
  Entonces el Destino pasa a Retired, su secreto se borra y el proveedor no tiene nada que limpiar (no se escribió replica.json)

Escenario: sin prueba
  Cuando pide el kit sin reauthProof
  Entonces 403 reauthentication_required y no se entrega nada

Escenario: cinco fallos
  Cuando falla la confirmación cinco veces
  Entonces la clave se regenera y el kit se puede pedir otra vez con una prueba nueva

Escenario: comprobar mi kit
  Dado un Destino Active
  Cuando el superadmin comprueba un kit guardado de otro Destino
  Entonces la respuesta es matches = false y no revela nada más

Escenario: permiso denegado
  Dado un admin en su Sesión Pwa
  Cuando pide el kit o lo comprueba
  Entonces 403 superadmin_required

Escenario: anillo perdido
  Dado un Destino cuyo secreto no se puede descifrar
  Cuando se cargan sus secretos
  Entonces el resultado es Unreadable

Escenario: nombre de aplicación fijo
  Dado un secreto protegido
  Cuando se cambia la ruta de contenido de la aplicación y se relee
  Entonces se descifra igual

Escenario: la clave no se filtra
  Dado un registro de logs y de auditoría capturado durante el alta, la confirmación, la comprobación y la regeneración
  Cuando se busca la clave en Base32, hexadecimal y Base64
  Entonces no aparece
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios | Formato del kit, grupo 10 y suma de control (detecta una errata de un carácter), QR que se decodifica al mismo texto |
| Aplicación | Permisos, entrega con el alta, confirmación, regeneración, comprobación, caducidad |
| Integración | Data Protection con PostgreSQL y nombre de aplicación fijo; búsqueda de la clave en logs y auditoría |

## Notas de diseño
- Grupo 10 y no la suma de control, porque esta se deduce del resto y no prueba que se haya guardado la clave **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0405
titulo: Generar la clave maestra, protegerla y entregar el kit de recuperación una sola vez con confirmación
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0043, ADR-0014, ADR-0037, ADR-0025]
depende_de: [0400, 0403, 0404]
estado: pendiente
---

## Contexto
Decisión del usuario: la clave maestra aleatoria del Destino se entrega una sola vez al superadmin como kit de recuperación (texto y QR), con confirmación de que la ha guardado, y en el servidor se guarda protegida. Ver [replication.md §18.8](../../docs/modules/replication.md#188-cifrado-y-custodia-de-la-clave).

## Alcance
- Generación de 256 bits con `RandomNumberGenerator` al crear el Destino; `KeyId = 1`; `KeyCheck`.
- `IReplicaSecretStore` con Data Protection (propósito `DeviceCloud.Replication.TargetSecret.v1`): clave y credenciales en `ReplicationTargetSecret`; `LoadAsync` devuelve `Missing` o `Unreadable` sin excepción si falta la fila o el anillo no la descifra.
- Kit en texto: Base32 de Crockford por grupos con suma de control (CRC-32 truncado a 4 caracteres), comprobación, datos del Destino sin credenciales e instrucciones; QR con `dcrk1:<clave>:<targetId>:<comprobación>` en SVG con la biblioteca de [Q129](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (provisional `QRCoder`, MIT, solo en `Replication.Infrastructure`).
- `IssueKit` (prueba `replica_key`; una vez, en `PendingKit`), `ConfirmKit` (último grupo, comparación en tiempo constante; 5 fallos → clave regenerada y kit entregable otra vez), `RegenerateKey` (prueba `replica_key`, solo en `PendingKit`).
- Caducidad de `PendingKit` (24 h): el Destino pasa a `Retired` y se borra su secreto.
- La respuesta del kit con `Cache-Control: no-store`; ninguna otra respuesta lo contiene.
- Redacción en logs: los tipos con la clave o las credenciales tienen `ToString` redactado y el registro de peticiones excluye esas rutas del cuerpo.
- Auditoría `replication.replica.kit.issued`, `.confirmed`, `.regenerated` y `.confirm_failed` con la comprobación de 8 hex.

## Fuera de alcance
- La pantalla (0434). El alta del Destino (0412).

## Criterios de aceptación
```gherkin
Escenario: entrega única
  Dado un Destino PendingKit y el superadmin con una prueba replica_key
  Cuando pide el kit
  Entonces recibe el texto y el QR, y una segunda petición responde 409 kit_already_issued

Escenario: sin prueba
  Cuando pide el kit sin reauthProof
  Entonces 403 reauthentication_required y no se entrega nada

Escenario: confirmación correcta
  Cuando escribe el último grupo de la clave
  Entonces el Destino pasa a Active y el kit no se puede volver a pedir

Escenario: confirmación errónea
  Cuando escribe otro grupo
  Entonces 400 kit_confirmation_mismatch y se audita confirm_failed

Escenario: cinco fallos
  Cuando falla la confirmación cinco veces
  Entonces la clave se regenera y el kit se puede entregar otra vez con una prueba nueva

Escenario: permiso denegado
  Dado un admin en su Sesión Pwa
  Cuando pide el kit de un Destino
  Entonces 403 superadmin_required

Escenario: anillo perdido
  Dado un Destino cuyo secreto no se puede descifrar
  Cuando se cargan sus secretos
  Entonces el resultado es Unreadable

Escenario: la clave no se filtra
  Dado un registro de logs y de auditoría capturado durante el alta, la entrega y la confirmación
  Cuando se busca la clave en Base32, hexadecimal y Base64
  Entonces no aparece
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios | Formato del kit y suma de control (detecta una errata de un carácter), QR que se decodifica al mismo texto |
| Aplicación | Permisos, entrega única, confirmación, regeneración, caducidad |
| Integración | Data Protection con PostgreSQL; búsqueda de la clave en logs y auditoría |

## Notas de diseño
- Si el usuario rechaza la biblioteca del QR (Q129), el kit se entrega solo en texto y el QR se genera en la PWA con la alternativa que decida.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

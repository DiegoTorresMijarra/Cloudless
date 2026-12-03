---
id: 0449
titulo: Regenerar las claves tras perder el certificado del anillo con los pasos de reinicio de la reconstrucción
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0046, ADR-0042, ADR-0043, ADR-0045]
depende_de: [0359, 0398, 0426, 0448]
estado: pendiente
---

## Contexto
Decisión del usuario en [Q133](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-23): perder el certificado del anillo equivale a regenerar las claves, igual que tras una restauración de E10:
- Sesiones y Tokens revocados;
- Dispositivos revinculados;
- secretos de canales reintroducidos;
- Destinos de réplica reconectados con su kit.

El procedimiento se documenta. Con el certificado perdido el Host no arranca (0448) y nada se regenera en silencio. Este issue da la salida explícita: un comando que deja el servidor como tras una reconstrucción, pero **con las contraseñas**. Ver [ADR-0046](../../docs/adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md), punto 8, [identity.md §19.5](../../docs/modules/identity.md#195-certificado-perdido) y [replication-s3.md §8](../../docs/modules/replication-s3.md#8-cifrado-y-custodia-de-la-clave).

**Por qué está en E11**: reutiliza el catálogo de exclusiones (0359) y los pasos de reinicio de E10 (0372, 0398), y su consecuencia más cara es la reconexión de los Destinos S3 con su kit (0426). Va después de todos ellos para que las dependencias apunten a números menores.

## Alcance
- **Comando** `devicecloud-server keyring reset --lost-certificate` (modo de línea de órdenes del Host de 0040, sin servidor HTTP). Sin `--lost-certificate`, termina con un error de uso y no cambia nada.
  1. Valida el certificado actual montado igual que 0022 (`certificate_missing`, `certificate_invalid`). Es el **nuevo**, generado con `keyring create-certificate` (0448).
  2. Si **todas** las claves del anillo se descifran con los certificados montados, se niega con `key_ring_readable`: no hay nada que regenerar.
  3. Anota el progreso con el mecanismo de la reconstrucción (0370) y el origen nuevo `SourceKind = KeyRingReset`.
  4. En una transacción, **vacía** las tablas del catálogo de exclusiones de ADR-0042 (`IDumpExclusionCatalog`, 0359), salvo `UserCredential` y `LoginLockout`, que no dependen del anillo. Entre ellas están el anillo, las claves de OpenIddict, `oidc_tokens`, `oidc_authorizations`, `DeviceLinkCode`, `ReauthenticationProof`, `VapidKey`, `WebPushSubscription`, `WebhookChannel`, `ConfirmationNonce` y `ReplicationTargetSecret`.
  5. Ejecuta los **pasos de reinicio** (`IPostRestoreStep`) en el orden de la reconstrucción, con el mismo progreso; es reanudable.
  6. Audita `identity.keyring.reset` (principal `System`) con los recuentos por tabla y por paso.
  7. Escribe en la salida estándar los pasos siguientes.
- **Contexto de la reconstrucción** para los pasos: servicio con ámbito `IRestoreContext { SourceKind }`, aditivo, sin cambiar la firma de `IPostRestoreStep`. Los pasos que escriben un motivo usan `key_ring_reset` cuando el origen es `KeyRingReset`:
  - Identity: Tokens revocados con motivo `key_ring_reset`; `Device.RelinkRequiredReason = key_ring_reset`, valor nuevo.
  - El resto de pasos no cambia de efecto.
- **Pasos siguientes** que imprime el comando y documenta `deploy/README.md` («Certificado perdido», completa la sección de 0448):
  1. arrancar;
  2. el superadmin entra con su contraseña de siempre;
  3. emitir de nuevo los Tokens y las conexiones de IA;
  4. revincular los Dispositivos;
  5. configurar otra vez los webhooks y Web Push;
  6. reactivar los Destinos de export;
  7. reconectar cada Destino S3 con sus credenciales y su **kit**; sin el kit, crear un Destino nuevo;
  8. guardar una copia del certificado nuevo.

## Fuera de alcance
- Generar el certificado y comprobar el anillo al arrancar (0448).
- Las pruebas de robo de la base de datos y de exclusión del certificado (0450).
- La pantalla de reconexión, que ya existe (0441).
- Cualquier ruta de la API para esto: el comando solo lo ejecuta quien administra el host.

## Criterios de aceptación
```gherkin
Escenario: regenerar tras perder el certificado
  Dado un servidor con usuarios, un Token dc_ak_, un Dispositivo vinculado, un webhook, una suscripción Web Push, un Destino de export y un Destino S3 Active, cuyo certificado se ha perdido
  Cuando el operador monta un certificado nuevo, ejecuta keyring reset --lost-certificate y arranca el Host
  Entonces el Host arranca, "ana" entra con su contraseña de siempre, el Token responde 401, el Dispositivo está en relink_required con motivo key_ring_reset, el webhook ya no se puede usar sin configurarlo otra vez, la suscripción ya no existe, hay claves VAPID nuevas, el Destino de export está Disabled(server_restored) y el Destino S3 está Disabled(server_restored) con ReconcileRequired

Escenario: reconectar el Destino S3 con su kit
  Dado ese Destino S3 tras el reset
  Cuando el superadmin lo reconecta con las credenciales, el kit y una prueba replica_key
  Entonces queda Active con ManualRunRequired y la siguiente Ejecución manual descifra lo remoto con la clave del kit

Escenario: Destino S3 sin el kit correcto
  Dado ese Destino S3 tras el reset
  Cuando el superadmin lo reconecta con un kit de otro Destino
  Entonces 400 kit_mismatch y el Destino sigue deshabilitado

Escenario: anillo legible
  Dado un servidor cuyo anillo se descifra con el certificado montado
  Cuando se ejecuta keyring reset --lost-certificate
  Entonces termina con key_ring_readable y ninguna tabla cambia

Escenario: sin certificado nuevo
  Dado ningún certificado montado
  Cuando se ejecuta keyring reset --lost-certificate
  Entonces termina con certificate_missing y ninguna tabla cambia

Escenario: sin la marca explícita
  Cuando se ejecuta keyring reset sin --lost-certificate
  Entonces termina con un error de uso y ninguna tabla cambia

Escenario: comando interrumpido
  Dado un reset cortado después del paso de Identity
  Cuando se repite
  Entonces sigue desde el paso siguiente, no vuelve a vaciar tablas ni a revocar y la auditoría tiene un solo identity.keyring.reset completo

Escenario: permiso denegado, sin vía remota
  Dado un superadmin con Sesión Pwa
  Cuando busca en la API una ruta para regenerar las claves
  Entonces no existe: solo quien administra el host puede ejecutar el comando
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Comando con PostgreSQL y el motor S3 local (Testcontainers): efectos en todos los módulos, reconexión con kit y con kit equivocado, negativa con el anillo legible y sin certificado, reanudación, recuentos de la auditoría |
| Arquitectura | Ninguna ruta de la API llega al comando `keyring`; `IRestoreContext` está en `Replication.Contracts` y no lo implementa ningún módulo salvo Replication |

## Notas de diseño
- Vaciar las tablas del catálogo, en lugar de una lista propia, garantiza que el estado sea el de una reconstrucción. Un módulo que añada un secreto al catálogo queda cubierto sin tocar este comando. `UserCredential` y `LoginLockout` se excluyen porque son verificadores y estado que no dependen del anillo **(decisión local)**.
- Los pasos de reinicio se reutilizan tal cual. Por eso los Destinos de export también quedan `Disabled(server_restored)`, aunque su volcado del disco no corra peligro: se acepta para no ramificar los pasos, y el superadmin los reactiva a mano **(decisión local, reversible)**.
- «Anillo legible» significa que todas las claves se descifran. Si solo fallan algunas (por ejemplo, falta un certificado anterior), el comando actúa y el mensaje de 0448 ya habrá indicado qué huella falta, por si el certificado existe en otro sitio **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

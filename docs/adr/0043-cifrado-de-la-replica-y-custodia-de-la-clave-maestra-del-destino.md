# ADR-0043: Cifrado de la réplica y custodia de la clave maestra del Destino

- Estado: Aceptado (el cifrado obligatorio, la clave maestra aleatoria por Destino, el kit entregado una sola vez con confirmación, el cifrado de nombres y metadatos, la aceptación de la fuga por tamaño y la biblioteca del QR son decisión del usuario del 2026-11-23, entrevista de E11 y revisión del PR #23; el formato, los nombres de objeto, la reautenticación y la política de rotación son propuesta del agente)
- Fecha: 2026-11-23
- **Sustituye parcialmente a [ADR-0014](0014-cifrado.md)**: solo en que el cifrado de la réplica a la nube deja de ser **opcional** y pasa a ser **obligatorio**. El cifrado en reposo en el servidor, el export a disco en claro por defecto ([ADR-0019](0019-export-disco-externo.md)) y el E2E futuro de ADR-0014 siguen vigentes, y este ADR concreta su puerto `IContentCipher` y su kit de recuperación.
- **Sustituye parcialmente a [ADR-0015](0015-replica-nube-externa.md)**: solo en que el cifrado deja de ser una opción por `ReplicationBinding` («con … cifrado») y pasa a ser obligatorio en todo Destino de réplica a la nube.
- Complementa a [ADR-0037](0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) (propósito nuevo de reautenticación, como hizo [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) con `export_dump`) y a ADR-0042 (la tabla de secretos de los Destinos remotos que reservaba para E11)

## Contexto y problema
[ADR-0014](0014-cifrado.md) (`Propuesto`) decide un puerto `IContentCipher` aplicado por Destino: AES-256-GCM por Blob, claves derivadas de una clave maestra del Destino, guardada protegida en el servidor y exportada como **kit de recuperación** que custodia el superadmin. Para la réplica, el cifrado era **opcional**. E10 dejó el modo cifrado para E11 ([ADR-0040](0040-puerto-minimo-de-destinos-de-export-y-replica.md), `Capabilities.Encryption`).

Decisiones del usuario en la entrevista de E11 (2026-11-23):
- El cifrado es **obligatorio** en toda réplica a la nube: `IContentCipher`, AES-256-GCM por Blob, claves derivadas de una **clave maestra aleatoria del Destino**.
- La clave se entrega **una sola vez** al superadmin como **kit de recuperación** (texto y QR), con **confirmación** de que la ha guardado. En el servidor se guarda protegida.
- También van cifrados los **nombres, las rutas y los metadatos** (manifiesto). El agente decide si las claves de objeto revelan algo y lo justifica.
- El volcado sin secretos de ADR-0042 excluye el anillo de Data Protection: la reconstrucción desde la nube pide el kit.

En la revisión del PR #23 el usuario aceptó como **riesgo residual** la fuga por tamaño (U6) y aprobó `QRCoder` para el QR (Q129).

Quedaban por decidir: el formato del objeto cifrado (un Blob puede pesar decenas de GiB y AES-GCM no admite mensajes tan largos ni flujos), cómo se nombran los objetos, qué protege la clave en el servidor, quién puede ver el kit y con qué prueba, y qué pasa si se pierde o hay que cambiarla.

## Opciones consideradas
- **Formato**: (A) AES-GCM de un solo mensaje por Blob: no admite flujo, limita el tamaño y obliga a tener el Blob en memoria o en disco; (B) **AES-256-GCM por trozos** con una clave por objeto derivada con HKDF de la clave maestra y una sal aleatoria, nonce por contador y marca de último trozo (construcción STREAM); (C) una biblioteca externa (age, libsodium): añade una dependencia que los ADR no recogen.
- **Nombres de objeto**: (A) el SHA-256 en claro: el proveedor podría confirmar por el nombre si guardamos un fichero conocido y correlacionar réplicas; (B) **HMAC-SHA256 del SHA-256 con una clave derivada**: deduplica dentro del Destino sin revelar el hash; (C) nombres aleatorios: pierde la idempotencia por hash.
- **Rotación de la clave maestra**: (A) versiones de clave con recifrado de todo lo remoto; (B) **sin rotación en sitio**: cambiar la clave es crear un Destino nuevo y retirar el anterior cuando el nuevo esté completo.

## Decisión
1. **Puerto** `IContentCipher` en `DeviceCloud.Replication.Application`; adaptador `AesGcmContentCipher` en `DeviceCloud.Replication.Infrastructure` con `System.Security.Cryptography` (`AesGcm`, `HKDF`, `HMACSHA256`), **sin dependencias nuevas**.
2. **Formato del objeto cifrado, versión 1** (formato B), fijado byte a byte en [replication.md §18.8](../modules/replication.md#188-cifrado-y-custodia-de-la-clave):
   - Cabecera en claro de 43 bytes: `DCRE` (4), versión (1), tipo de objeto (1: `blob`, `meta`, `commit`, `dump`, `keycheck`), `KeyId` (4, 1 en E11), log2 del tamaño de trozo (1; solo `20`, 1 MiB, comprobado antes de reservar memoria) y una **sal aleatoria de 32 bytes** por objeto.
   - Clave del objeto = `HKDF-SHA256(clave maestra, sal, "devicecloud/replica/v1/content/<tipo>")`. Como cada objeto tiene su propia clave, el nonce de 96 bits es el número de trozo (64 bits) más un byte que marca el **último** trozo y tres bytes a cero: el número de trozos queda **autenticado** y no se puede reordenar, quitar, añadir ni truncar sin que falle la autenticación. Bytes después del último trozo son un error.
   - Datos adicionales autenticados de cada trozo: la cabecera y el **nombre del objeto**. Un proveedor que cambie un objeto por otro hace fallar el descifrado.
   - En los Blobs, además, el lector comprueba el SHA-256 del contenido descifrado.
   - Una subida multiparte cortada de un Blob se reanuda volviendo a cifrar desde el trozo de la parte pendiente con la **misma sal**, que se guarda en el servidor (no es secreta). Solo los Blobs se reanudan; el resto se vuelve a subir entero.
3. **Nombres de objeto**: los Blobs se guardan como `b/<hh>/<HMAC-SHA256(clave de nombres, sha256)>`, con la clave de nombres derivada de la maestra. El nombre no revela el hash del contenido ni permite correlacionar dos réplicas con claves distintas, y la escritura sigue siendo idempotente por hash. El resto de objetos (metadatos, confirmaciones, volcado) se nombran por número de secuencia e identificador de Ejecución, que no dicen nada del contenido.
4. **Qué ve el proveedor** (riesgo residual **aceptado por el usuario**, U6 de la revisión del PR #23; sin relleno, por coste):
   - el número de objetos, las fechas de subida y el marcador en claro (formato, identificadores aleatorios de la instancia y del Destino, comprobación de la clave);
   - el **tamaño exacto** de cada contenido (el cifrado añade una cantidad fija): con un fichero conocido de tamaño poco común, el proveedor puede **confirmar con alta probabilidad** que la réplica lo contiene;
   - la **deduplicación**: como el nombre HMAC es determinista por contenido, ve que un contenido no se vuelve a subir aunque reaparezca.
   Nunca ve nombres, rutas, Espacios, usuarios, hashes ni ACL: todo eso va en los metadatos cifrados.
5. **Clave maestra**: 256 bits de `RandomNumberGenerator`, una por Destino, generada al darlo de alta.
   - Se guarda **protegida con Data Protection** (con `SetApplicationName` fijo) en una tabla del esquema `replication` que el volcado **excluye** (ADR-0042). En memoria solo mientras la usa una Ejecución, y se borra al terminar.
   - **Límite de la protección**: el anillo de Data Protection vive en la **misma PostgreSQL**. El **volcado** no da la clave, pero el robo de la base de datos entera o del host **sí**. Es un riesgo residual documentado; protegerlo en reposo queda como pregunta abierta (Q133).
   - El marcador y el Destino guardan una **comprobación** (los 16 primeros bytes de un HMAC con una clave derivada), que permite validar un kit sin descargar nada y no revela la clave.
6. **Kit de recuperación de la réplica** (distinto del `recovery-kit.txt` sin secretos de E10):
   - Contiene la clave en Base32 de Crockford por grupos con suma de control, la comprobación, el Destino (endpoint, contenedor del proveedor, prefijo, identificadores) e instrucciones. **No** contiene las credenciales del proveedor. El QR (SVG, con `QRCoder`, MIT, aprobado en Q129) codifica la clave, el Destino y la comprobación.
   - Se entrega **una sola vez**, en la **misma respuesta del alta**, que ya exige la reautenticación con el propósito nuevo **`replica_key`** (ADR-0037).
   - El Destino no replica, ni escribe nada en el proveedor, hasta que el superadmin **confirma** que lo ha guardado escribiendo un grupo concreto de la clave (el décimo). Si la respuesta del alta se perdió, se puede pedir con otra prueba un kit **con una clave nueva** (nunca la anterior). Después de confirmarlo, el servidor **nunca** vuelve a mostrar la clave; «Comprobar mi kit» solo dice si un kit guardado corresponde al Destino.
7. **El kit es un secreto**: nunca va a los logs (tampoco los cuerpos de las peticiones que lo llevan), a la auditoría (solo la comprobación y el hecho de haberlo entregado), al volcado, a los avisos ni a MCP. La respuesta que lo entrega no se guarda en caché. Un test busca la clave en los logs y en la auditoría capturados y falla si la encuentra.
8. **Reautenticación `replica_key`**: la exigen el alta de un Destino de réplica (también al conectar una existente o en solo lectura), generar un kit nuevo, cambiar el endpoint, el contenedor, el prefijo o las credenciales, probar las credenciales guardadas contra otra conexión, activar Object Lock, cambiar su modo o alargar la papelera con Object Lock, reconectar y borrar lo remoto. Mismas reglas que `approval` y `export_dump` (solo Sesión `Pwa` con `Authorization: Bearer`, prueba de 5 minutos y un solo uso, ligada al Destino). Motivo: con una Sesión `Pwa` robada se podría crear un Destino hacia un proveedor del atacante y recibir su clave, o mandar las credenciales guardadas a otro endpoint.
9. **Sin rotación de la clave maestra en sitio**: cambiarla (por ejemplo, si el kit se ha filtrado) es crear un Destino nuevo, esperar a su primera Ejecución completa y retirar el antiguo borrando lo remoto. El formato guarda `KeyId` para poder añadir rotación en el futuro sin cambiar de versión. Las **credenciales del proveedor** sí se rotan en sitio (con `replica_key`).
10. **Clave perdida**: si se pierden a la vez el servidor y el kit, la réplica es **irrecuperable** por diseño; la PWA y la guía lo dicen. Si se pierde el kit con el servidor vivo, la salida es la del punto 9.

## Consecuencias
- Positivas:
  - El proveedor no puede leer ni el contenido ni los nombres, ni deducir el hash de ningún objeto.
  - El cifrado no añade dependencias y admite Blobs de cualquier tamaño en flujo.
  - Un robo del volcado no da la clave: va protegida con un anillo que no viaja.
- Negativas:
  - Sin el kit, una réplica sin servidor no sirve de nada. La entrega única obliga al superadmin a custodiarlo bien.
  - Rotar la clave exige volver a subir toda la réplica.
  - El proveedor ve tamaños exactos, fechas y deduplicación: puede confirmar ficheros conocidos de tamaño poco común.
  - El robo de la base de datos entera o del host da la clave (Q133).
- Implementación: [replication.md §18](../modules/replication.md#18-ampliaciones-de-e11-réplica-a-s3), [identity.md §18](../modules/identity.md#18-ampliaciones-de-e11) e issues de [11-replica](../../issues/README.md#e11-réplica-11-replica).

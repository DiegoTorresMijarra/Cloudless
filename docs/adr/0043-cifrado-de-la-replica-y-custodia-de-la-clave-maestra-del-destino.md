# ADR-0043: Cifrado de la réplica y custodia de la clave maestra del Destino

- Estado: Aceptado (el cifrado obligatorio, la clave maestra aleatoria por Destino, el kit entregado una sola vez con confirmación y el cifrado de nombres y metadatos son decisión del usuario del 2026-11-23, entrevista de E11; el formato, los nombres de objeto, la reautenticación y la política de rotación son propuesta del agente)
- Fecha: 2026-11-23
- Concreta [ADR-0014](0014-cifrado.md) (que pasa a `Aceptado`, solo en su línea de estado) para la réplica a la nube. Complementa a [ADR-0037](0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md) (propósito nuevo de reautenticación, como hizo [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) con `export_dump`) y a ADR-0042 (la tabla de secretos de los Destinos remotos que reservaba para E11). No sustituye ni cambia la decisión de ninguno

## Contexto y problema
[ADR-0014](0014-cifrado.md) (`Propuesto`) decide un puerto `IContentCipher` aplicado por Destino: AES-256-GCM por Blob, claves derivadas de una clave maestra del Destino, guardada protegida en el servidor y exportada como **kit de recuperación** que custodia el superadmin. E10 dejó el modo cifrado para E11 ([ADR-0040](0040-puerto-minimo-de-destinos-de-export-y-replica.md), `Capabilities.Encryption`).

Decisiones del usuario en la entrevista de E11 (2026-11-23):
- El cifrado es **obligatorio** en toda réplica a la nube: `IContentCipher`, AES-256-GCM por Blob, claves derivadas de una **clave maestra aleatoria del Destino**.
- La clave se entrega **una sola vez** al superadmin como **kit de recuperación** (texto y QR), con **confirmación** de que la ha guardado. En el servidor se guarda protegida.
- También van cifrados los **nombres, las rutas y los metadatos** (manifiesto). El agente decide si las claves de objeto revelan algo y lo justifica.
- El volcado sin secretos de ADR-0042 excluye el anillo de Data Protection: la reconstrucción desde la nube pide el kit.

Quedaban por decidir: el formato del objeto cifrado (un Blob puede pesar decenas de GiB y AES-GCM no admite mensajes tan largos ni flujos), cómo se nombran los objetos, qué protege la clave en el servidor, quién puede ver el kit y con qué prueba, y qué pasa si se pierde o hay que cambiarla.

## Opciones consideradas
- **Formato**: (A) AES-GCM de un solo mensaje por Blob: no admite flujo, limita el tamaño y obliga a tener el Blob en memoria o en disco; (B) **AES-256-GCM por trozos** con una clave por objeto derivada con HKDF de la clave maestra y una sal aleatoria, nonce por contador y marca de último trozo (construcción STREAM); (C) una biblioteca externa (age, libsodium): añade una dependencia que los ADR no recogen.
- **Nombres de objeto**: (A) el SHA-256 en claro: el proveedor podría confirmar si guardamos un fichero conocido y correlacionar réplicas; (B) **HMAC-SHA256 del SHA-256 con una clave derivada**: deduplica dentro del Destino sin revelar el hash; (C) nombres aleatorios: pierde la idempotencia por hash.
- **Rotación de la clave maestra**: (A) versiones de clave con recifrado de todo lo remoto; (B) **sin rotación en sitio**: cambiar la clave es crear un Destino nuevo y retirar el anterior cuando el nuevo esté completo.

## Decisión
1. **Puerto** `IContentCipher` en `DeviceCloud.Replication.Application`; adaptador `AesGcmContentCipher` en `DeviceCloud.Replication.Infrastructure` con `System.Security.Cryptography` (`AesGcm`, `HKDF`, `HMACSHA256`), **sin dependencias nuevas**.
2. **Formato del objeto cifrado, versión 1** (formato B):
   - Cabecera en claro de 43 bytes: `DCRE`, versión del formato (1), tipo de objeto (`blob`, `meta`, `commit`, `dump`, `keycheck`), identificador de la clave (`KeyId`, entero; 1 en E11), tamaño de trozo (1 MiB) y una **sal aleatoria de 32 bytes** por objeto.
   - Clave del objeto = `HKDF-SHA256(clave maestra, sal, "devicecloud/replica/v1/content/<tipo>")`. Como cada objeto tiene su propia clave, el nonce de 96 bits es el número de trozo (64 bits) más un byte que marca el **último** trozo: no se puede reordenar, quitar ni truncar sin que falle la autenticación.
   - Datos adicionales autenticados de cada trozo: la cabecera y el **nombre del objeto**. Un proveedor que cambie un objeto por otro hace fallar el descifrado.
   - En los Blobs, además, el lector comprueba el SHA-256 del contenido descifrado.
   - Una subida multiparte cortada se reanuda volviendo a cifrar desde el trozo de la parte pendiente con la misma sal, que se guarda en el servidor (no es secreta).
3. **Nombres de objeto**: los Blobs se guardan como `b/<hh>/<HMAC-SHA256(clave de nombres, sha256)>`, con la clave de nombres derivada de la maestra. El proveedor no ve el hash del contenido, no puede confirmar si la réplica contiene un fichero conocido ni correlacionar dos réplicas, y la escritura sigue siendo idempotente por hash. El resto de objetos (metadatos, confirmaciones, volcado) se nombran por número de secuencia e identificador de Ejecución, que no dicen nada del contenido.
4. **Qué ve el proveedor** (riesgo residual aceptado y documentado): el número de objetos, su tamaño aproximado (sin relleno, por coste), las fechas de subida y el marcador en claro (formato, identificadores aleatorios de la instancia y del Destino, comprobación de la clave). Nunca nombres, rutas, Espacios, usuarios, hashes ni ACL: todo eso va en los metadatos cifrados.
5. **Clave maestra**: 256 bits de `RandomNumberGenerator`, una por Destino, generada al darlo de alta.
   - Se guarda **protegida con Data Protection** en una tabla del esquema `replication` que el volcado **excluye** (ADR-0042). En memoria solo mientras la usa una Ejecución, y se borra al terminar.
   - El marcador y el Destino guardan una **comprobación** (los 16 primeros bytes de un HMAC con una clave derivada), que permite validar un kit sin descargar nada y no revela la clave.
6. **Kit de recuperación de la réplica** (distinto del `recovery-kit.txt` sin secretos de E10):
   - Contiene la clave en Base32 de Crockford por grupos con suma de control, la comprobación, el Destino (endpoint, contenedor del proveedor, prefijo, identificadores) e instrucciones. **No** contiene las credenciales del proveedor.
   - Se entrega **una sola vez**, en texto y en QR, al superadmin en su Sesión `Pwa`, tras una **reautenticación** con el propósito nuevo **`replica_key`** (ADR-0037).
   - El Destino no replica nada hasta que el superadmin **confirma** que lo ha guardado escribiendo el último grupo de la clave. Mientras no lo confirme (nada subido todavía), puede regenerar la clave y ver el kit nuevo; después de confirmarlo, el servidor **nunca** vuelve a mostrar la clave.
7. **El kit es un secreto**: nunca va a los logs, a la auditoría (solo la comprobación y el hecho de haberlo entregado), al volcado, a los avisos ni a MCP. La respuesta que lo entrega no se guarda en caché. Un test busca la clave en los logs y en la auditoría capturados y falla si la encuentra.
8. **Reautenticación `replica_key`**: la exigen el alta de un Destino de réplica, ver el kit, regenerar la clave, cambiar el endpoint, el contenedor, el prefijo o las credenciales, reconectar o conectar una réplica existente y borrar lo remoto. Mismas reglas que `approval` y `export_dump` (solo Sesión `Pwa` con `Authorization: Bearer`, prueba de 5 minutos y un solo uso, ligada al Destino). Motivo: con una Sesión `Pwa` robada se podría crear un Destino hacia un proveedor del atacante y recibir su clave.
9. **Sin rotación de la clave maestra en sitio**: cambiarla (por ejemplo, si el kit se ha filtrado) es crear un Destino nuevo, esperar a su primera Ejecución completa y retirar el antiguo borrando lo remoto. El formato guarda `KeyId` para poder añadir rotación en el futuro sin cambiar de versión. Las **credenciales del proveedor** sí se rotan en sitio (con `replica_key`).
10. **Clave perdida**: si se pierden a la vez el servidor y el kit, la réplica es **irrecuperable** por diseño; la PWA y la guía lo dicen. Si se pierde el kit con el servidor vivo, la salida es la del punto 9.

## Consecuencias
- Positivas:
  - El proveedor no puede leer ni el contenido ni los nombres, ni confirmar qué ficheros guardamos.
  - El cifrado no añade dependencias y admite Blobs de cualquier tamaño en flujo.
  - Un robo de la base de datos o del volcado no da la clave: va protegida con un anillo que no viaja.
- Negativas:
  - Sin el kit, una réplica sin servidor no sirve de nada. La entrega única obliga al superadmin a custodiarlo bien.
  - Rotar la clave exige volver a subir toda la réplica.
  - El proveedor ve tamaños y fechas.
- Implementación: [replication.md §18](../modules/replication.md#18-ampliaciones-de-e11-réplica-a-s3), [identity.md §18](../modules/identity.md#18-ampliaciones-de-e11) e issues de [11-replica](../../issues/README.md#e11-réplica-11-replica).

# ADR-0046: Anillo de Data Protection cifrado en reposo con un certificado de la instalación

- Estado: Aceptado (el cifrado con `ProtectKeysWithCertificate`, la generación del certificado en la instalación, su montaje como secreto fuera del volumen de PostgreSQL, el alcance de la protección, la equivalencia de su pérdida con una regeneración de claves y la exclusión del certificado del volcado, los exports y las réplicas son decisión del usuario del 2026-11-23, que resuelve [Q133](../research/04-handoff-especificador.md#preguntas-abiertas); el paso de instalación, la caducidad, la rotación, las comprobaciones de arranque, el comando de regeneración y las cifras son propuesta del agente)
- Fecha: 2026-11-23
- Complementa a [ADR-0008](0008-identidad-puerto-openiddict.md) (claves de OpenIddict y anillo en PostgreSQL, Q28) y a [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (catálogo de secretos y pasos de reinicio). Concreta [ADR-0014](0014-cifrado.md) en el cifrado en reposo del servidor y corrige el riesgo residual que [ADR-0043](0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) dejaba en su punto 5 («el robo de la base de datos entera o del host sí da la clave», Q133). No sustituye ni cambia la decisión de ninguno de ellos

## Contexto y problema
Con [Q28](../research/04-handoff-especificador.md#preguntas-abiertas) el anillo de Data Protection se guarda en PostgreSQL (`PersistKeysToDbContext`) y protege los demás secretos del servidor: las claves de firma y cifrado de OpenIddict, las cookies y los tokens antiforgery (E1), los secretos y las URLs de los webhooks y las claves VAPID (E9) y, desde E11, la clave maestra y las credenciales de cada Destino de réplica (ADR-0043). El volcado del export lo excluye (ADR-0042), pero el anillo se guardaba **en claro** en la misma base de datos que los secretos que protege: quien robara la base de datos, su volumen o un volcado hecho por otra vía podía descifrarlo todo, también la clave maestra de la réplica, que da acceso a todo lo replicado (revisión del PR #23).

Decisiones del usuario (2026-11-23, Q133):
- El anillo se **cifra en reposo con `ProtectKeysWithCertificate`**, el mecanismo integrado de ASP.NET Core (`CertificateXmlEncryptor`).
- El certificado (PFX con clave privada) lo **genera la instalación**; el agente decide en qué paso.
- Se monta en el contenedor como **secreto**, **fuera del volumen de PostgreSQL**.
- Protege ante el robo de la base de datos, de su volumen o de un volcado. **No** protege ante el robo del host entero si su disco no está cifrado: es un riesgo residual y se mantiene la recomendación de LUKS (ADR-0014).
- **Perder el certificado** equivale a regenerar las claves, igual que tras una restauración de E10: Sesiones y Tokens revocados, Dispositivos revinculados, secretos de canales reintroducidos y Destinos de réplica reconectados con su kit.
- El certificado se puede copiar por separado, pero **nunca** va en el volcado, en los exports ni en las réplicas.

Quedaban por decidir: en qué paso se genera, cómo se comporta el servidor si el certificado falta o no es el que cifró el anillo, qué pasa cuando caduca y cómo se rota, y cómo se recupera el servidor si se pierde.

## Opciones consideradas
- **Paso de generación**: (A) el asistente de primer arranque (0021): demasiado tarde, porque el anillo y las claves de OpenIddict se crean al arrancar, antes del asistente, y escribir el secreto desde el servidor en marcha exigiría un montaje de escritura; (B) **un comando del contenedor, envuelto en el script de instalación**, que se ejecuta una vez antes del primer `docker compose up`; (C) solo un script del host con `openssl`: añade una herramienta del host que el despliegue no exige y otra forma de generar claves que probar.
- **Certificado ausente o equivocado**: (A) dejar que Data Protection lo resuelva: si no descifra una clave, la descarta y crea otra, lo que **regenera en silencio** y deja ilegibles todos los secretos protegidos; (B) **comprobar el anillo entero al arrancar** y no arrancar si alguna clave no se descifra.
- **Rotación**: (A) recifrar el anillo con el certificado nuevo (Data Protection no lo hace; habría que reescribir sus XML con código propio); (B) **certificado nuevo para las claves nuevas y los anteriores solo para descifrar** (`UnprotectKeysWithAnyCertificate`); (C) sin rotación.

## Decisión
**Paso B, comprobación B y rotación B.**

1. **Mecanismo**: la configuración de Data Protection de Identity (adaptador `DeviceCloud.Adapters.Identity.OpenIddict`, issue 0022) añade `ProtectKeysWithCertificate(<actual>)` y `UnprotectKeysWithAnyCertificate(<actual>, <anteriores>…)` a `PersistKeysToDbContext` y a `SetApplicationName("DeviceCloud")` ([identity.md §18.3](../modules/identity.md#183-nombre-de-aplicación-fijo-de-data-protection)). El actual se registra también para descifrar: la documentación de ASP.NET Core presenta `UnprotectKeysWithAnyCertificate` como la forma de descifrar con certificados que se pasan como objeto (rotación), y así el descifrado no depende del almacén X509 del contenedor, donde un certificado cargado de un fichero no está. Un test lo comprueba en un proceso nuevo (0022). Sin dependencias nuevas: todo es de la plataforma.
2. **Certificado** (propuesta local): autofirmado, RSA de 3072 bits (el cifrado XML de Data Protection transporta la clave con RSA-OAEP), sujeto `CN=DeviceCloud Data Protection`, uso de clave `KeyEncipherment`, validez de 100 años, en un PFX **sin contraseña** (una contraseña guardada junto al fichero no añade nada; lo protegen los permisos del fichero y el cifrado del disco). Se carga con `X509CertificateLoader` desde `DataProtection:CertificatePath` (por defecto `/run/secrets/dataprotection_cert`); los anteriores, desde `DataProtection:PreviousCertificatePaths`.
3. **Generación en la instalación**: el comando del contenedor `devicecloud-server keyring create-certificate --out <ruta>` (sin servidor HTTP, como `identity recover` de 0040) crea el PFX con `CertificateRequest`, **se niega a sobrescribir** un fichero existente y escribe en la salida estándar la huella SHA-1 (la que Data Protection guarda en cada clave) y la SHA-256 del fichero para anotarlas con la copia. El script de instalación `deploy/init-secrets.sh` lo ejecuta una vez antes del primer `docker compose up` y deja el fichero en `deploy/secrets/dataprotection.pfx` (ignorado por git), legible solo por el usuario no root del contenedor. Lo especifica el issue 0448.
4. **Montaje como secreto**: el compose declara el secreto `dataprotection_cert` (`file: ./secrets/dataprotection.pfx`), que aparece en `/run/secrets/dataprotection_cert` de solo lectura, **fuera del volumen `postgres-data`**; los anteriores, como secretos adicionales. El certificado no está nunca en PostgreSQL: el anillo solo guarda, en cada clave cifrada, la parte pública y la huella.
5. **Arranque** (decisión del agente pedida por el usuario: fallo explícito, nunca regenerar en silencio). Antes de arrancar los servicios alojados y antes de que nada use Data Protection, el Host comprueba (0022 y 0448):
   - que el certificado actual existe, se puede leer, es RSA y tiene clave privada, y lo mismo con cada anterior;
   - que **todas** las claves del anillo están cifradas con `CertificateXmlEncryptor` (una clave en claro es un error: nunca debería existir);
   - que la huella de cada clave está entre los certificados montados y que la clave se descifra;
   - que el anillo no está vacío si la instalación ya existe (hay claves de OpenIddict guardadas).

   Si algo falla, el Host **no arranca** (código de salida distinto de 0), no crea ninguna clave y escribe en la salida de error un mensaje que dice qué falta, con las huellas esperadas y las montadas, y remite a la guía: montar el certificado correcto o, si se ha perdido, el procedimiento del punto 8.
6. **Caducidad** (decisión del agente pedida por el usuario): `CertificateXmlEncryptor` no comprueba fechas ni cadena, así que un certificado caducado sigue cifrando y descifrando; 0448 lo comprueba con un test. Por eso la validez es larga y no hay aviso de caducidad ni rotación automática. El Host registra al arrancar la huella y la fecha de caducidad (no son secretas).
7. **Rotación** (decisión del agente pedida por el usuario): manual y solo si hace falta (por ejemplo, si se sospecha que se ha copiado el PFX sin la base de datos):
   - se genera otro certificado, se monta como actual y el anterior pasa a la lista de anteriores;
   - las claves nuevas del anillo se cifran con el actual; las existentes **siguen cifradas con el anterior**, porque Data Protection no las recifra, y se conservan aunque caduquen para descifrar lo que protegieron;
   - por eso un certificado anterior se tiene que conservar mientras el anillo tenga claves cifradas con él, en la práctica siempre. El Host avisa en el log si un anterior no lo usa ninguna clave (se podría retirar).

   Retirarlo antes equivale a perderlo (punto 8). Recifrar el anillo con un comando propio queda fuera del MVP.
8. **Certificado perdido** (decisión del usuario; mecanismo propuesto por el agente, issue 0449): `devicecloud-server keyring reset --lost-certificate`, con un certificado **nuevo** ya montado:
   - se niega a actuar si el anillo se descifra con los certificados montados (`key_ring_readable`): solo actúa cuando de verdad no se puede leer;
   - vacía las tablas del **catálogo de exclusiones de ADR-0042**, salvo `UserCredential` y `LoginLockout`, que no dependen del anillo. El estado queda igual que tras una reconstrucción, pero **con las contraseñas**;
   - ejecuta los **pasos de reinicio** (`IPostRestoreStep`) en el orden de la reconstrucción, con el origen nuevo `KeyRingReset` y el motivo `key_ring_reset`. El comando es reanudable con el mismo progreso que la reconstrucción y se audita como `identity.keyring.reset`.

   Consecuencias, las de una restauración de E10:
   - Sesiones, refresh tokens y Tokens (`dc_ai_`, `dc_ak_`) revocados;
   - Dispositivos en `relink_required` e Invitaciones invalidadas;
   - aprobaciones caducadas;
   - webhooks y Web Push que se configuran otra vez, y claves VAPID nuevas;
   - Destinos de export deshabilitados, que se reactivan a mano;
   - Destinos de réplica que se reconectan con credenciales y **kit**. Sin el kit, esa réplica ya no se puede leer y se crea un Destino nuevo.

   A diferencia de la reconstrucción, los usuarios **conservan su contraseña**.
9. **Copia y exclusiones** (decisión del usuario):
   - **Copia separada**: el instalador recomienda guardar una copia del PFX fuera del servidor, en un gestor de contraseñas o un soporte cifrado, **nunca** junto a los discos de export ni en la nube de la réplica.
   - **Catálogo de secretos de ADR-0042**: su clasificación, tal como la recogen [identity.md §17.1](../modules/identity.md#171-tablas-de-identity-en-el-volcado) y [replication.md §7.2](../modules/replication.md#72-cómo), lleva una nota de referencia: «Certificado del anillo: fuera de la base de datos y del volumen; nunca se exporta». No es una entrada de `IDumpExclusionContribution` y no se excluye nada nuevo, porque el certificado no está en ninguna tabla y el anillo ya está excluido.
   - **Código del export y de la réplica**: nunca lee `/run/secrets`. Un test (0450) busca la huella, la parte pública y la clave privada del certificado en el volcado, en el disco de export y en los objetos de la réplica (descifrados) y falla si las encuentra.
   - **Servidor reconstruido**: reconstruir desde un export o desde la réplica **no** necesita el certificado antiguo, porque el anillo no viaja. El servidor nuevo genera el suyo al instalarse.
10. **Riesgo residual** (decisión del usuario): ante el robo del **host entero** con el disco sin cifrar, el atacante tiene la base de datos y el certificado, que están en el mismo disco. Lo mismo pasa con quien tenga `root` en el host en marcha, que puede leer el secreto y la memoria del proceso. La mitigación sigue siendo el cifrado del disco del host (LUKS, ADR-0014). Una copia del volumen de PostgreSQL hecha por el usuario con sus herramientas queda protegida si no incluye `deploy/secrets/`.

## Consecuencias
- Positivas:
  - El robo de la base de datos, de su volumen o de un volcado ya no da las claves de OpenIddict, los secretos de los canales ni la clave maestra de la réplica.
  - Un certificado ausente o equivocado se detecta al arrancar con un mensaje claro, y nunca se regeneran claves en silencio.
  - Sin dependencias nuevas.
- Negativas:
  - Hay un secreto más que custodiar, y su pérdida tiene el coste de una regeneración de claves (punto 8).
  - La instalación tiene un paso previo obligatorio, también en desarrollo: sin certificado el Host no arranca. Los tests generan uno efímero.
  - Un certificado rotado no se puede retirar mientras el anillo tenga claves cifradas con él.
  - El robo del host entero sin cifrar sigue dándolo todo.
- Implementación: [identity.md §19](../modules/identity.md#19-cifrado-del-anillo-en-reposo-q133), [replication.md §18.8 y §18.24](../modules/replication.md#188-cifrado-y-custodia-de-la-clave) e issues 0022, 0405, 0443, 0448, 0449 y 0450.

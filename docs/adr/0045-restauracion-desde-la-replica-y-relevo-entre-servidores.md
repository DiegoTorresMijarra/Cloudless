# ADR-0045: Restauración desde la réplica: reconstrucción completa, Nodos sueltos, solo lectura y relevo entre servidores

- Estado: Aceptado (la reconstrucción completa desde la nube con el kit, la restauración de Nodos sueltos desde la PWA, quién restaura (`restore` + `read`, U3, resuelve Q132), el contenido siempre descargado de la réplica y la conexión en solo lectura con confirmación al tomar una réplica activa (U5) son decisión del usuario del 2026-11-23, entrevista de E11 y revisión del PR #23; el mecanismo, la regla de los Nodos purgados y el relevo son propuesta del agente)
- Fecha: 2026-11-23
- Complementa a [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (amplía la reconstrucción a una réplica cifrada), a [ADR-0043](0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md), a [ADR-0044](0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) y a [ADR-0023](0023-precisiones-de-e3-al-modelo-de-autorizacion.md)/[ADR-0025](0025-control-total-del-superadmin-solo-en-sesiones-pwa.md) (auditoría del acceso del superadmin). No sustituye ni cambia la decisión de ninguno

## Contexto y problema
[ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) define `restore-from-export`, que reconstruye un servidor desde un disco con volcado. Decisiones del usuario en la entrevista de E11 (2026-11-23):
- **Reconstrucción completa desde la nube**, reutilizando y ampliando el comando de E10, con el kit de recuperación.
- **Restaurar Nodos sueltos** (un fichero o una carpeta perdidos en el servidor) **desde la PWA** a un Espacio, desde la réplica, con las reglas de autorización y cuota de restauración existentes.

En la revisión del PR #23 el usuario decidió además:
- **U3** (resuelve Q132): restaura quien tenga **`restore` + `read`** sobre el Nodo; el contenido se **descarga y descifra siempre** de la nube, nunca se reutiliza un Blob local por hash (contra el *confused deputy*); el superadmin explora y restaura con la auditoría `storage.superadmin.access`.
- **U5**: un modo de conexión **solo lectura**, sin relevo ni escrituras, para explorar, restaurar y hacer simulacros; y una **confirmación explícita** para tomar una réplica en la que otro servidor sigue escribiendo.

Faltaba decidir cómo se usa una réplica cuando el servidor que la creó ya no existe (alcance parcial, sin volcado), qué pasa con los Destinos S3 tras cualquier reconstrucción (el anillo de Data Protection no viaja, así que sus credenciales y su clave son ilegibles), cómo se evita que dos servidores escriban a la vez en la misma réplica y qué permisos valen para un Nodo que ya no existe en el servidor.

## Opciones consideradas
- **Reconstrucción**: (A) un comando aparte; (B) **el mismo flujo de E10 con dos orígenes** (disco o réplica) detrás de una interfaz común, y un comando `restore-from-replica`.
- **Réplicas sin servidor**: (A) solo con volcado (alcance «servidor completo»); (B) **«conectar una réplica existente»** desde un servidor nuevo, con el kit, que reconstruye el estado de réplica desde el manifiesto, tomando el relevo o **en solo lectura**.
- **Permisos sobre un Nodo purgado**: (A) solo el superadmin; (B) la ACL del manifiesto; (C) **los permisos efectivos del antepasado más cercano que sigue existiendo, solo si la cadena purgada no tenía ACE propias** (en otro caso, solo el superadmin).

## Decisión
1. **`devicecloud-server restore-from-replica`** (comando del contenedor, como `restore-from-export`), con el endpoint, la región, el contenedor del proveedor, el prefijo y el estilo de direcciones como opciones; las credenciales por variables de entorno y el **kit por fichero o entrada estándar** (nunca en la línea de órdenes).
   - Valida el kit contra el marcador y el objeto `keycheck`, elige la última confirmación con volcado de un registro aceptado (u otra que se indique) y descarga el volcado descifrándolo y comprobando su suma. Si hay confirmaciones posteriores (otro servidor sigue escribiendo), lo avisa, también en `--dry-run`.
   - Sigue los pasos de E10: comprobaciones de destino vacío y versiones, `pg_restore`, migraciones, importación de los Blobs que referencia el volcado (descifrados y comprobados; con versionado, la última versión que descifra), reconciliación de lo que falte y pasos de reinicio.
   - Es reanudable con el mismo progreso de E10, que guarda además el tipo de origen. Con `--dry-run` solo comprueba e informa.
   - **No escribe nada** en el proveedor: sirve como simulacro de recuperación. La reconstrucción **no guarda** ni la clave ni las credenciales en el servidor nuevo.
2. **Tras cualquier reconstrucción** (desde un disco o desde la réplica), los Destinos S3 quedan `Disabled(server_restored)`, sin secretos legibles y con la **reconciliación pendiente**. El superadmin los **reconecta** desde la PWA con las credenciales y el kit, tras reautenticarse (`replica_key`). La reconexión comprueba el kit contra la comprobación guardada, reconcilia, toma el relevo y **exige una Ejecución manual** de cada vínculo antes de que vuelvan las automáticas. La PWA avisa de cuántos elementos de la réplica, más recientes que el volcado, pasarán a la papelera remota, donde se pueden restaurar durante sus días de papelera.
3. **Conectar una réplica existente** (un servidor nuevo sin volcado, o una réplica de alcance parcial), con el kit en lugar de una clave nueva, en dos modos:
   - **Tomando el relevo**: reconstruye el estado de réplica desde la última instantánea y el diario del manifiesto. Sus vínculos quedan **separados**: sin raíz en este servidor y sin Ejecuciones, pero sus Nodos se pueden restaurar. Al quitar un vínculo separado, lo suyo pasa a la papelera remota.
   - **Solo lectura** (U5): igual, pero sin relevo, sin escribir el marcador ni nada en el proveedor, sin vínculos activos ni Ejecuciones de réplica. Sirve para explorar, restaurar Nodos y hacer simulacros mientras el servidor original sigue replicando.
4. **Relevo**: conectar o reconectar con relevo reescribe el identificador de registro del marcador y anota hasta qué número de confirmación valen las del registro anterior (relevo atómico de ADR-0044). Exige confirmación explícita si el marcador era de otra instancia y, si la última confirmación remota es **posterior** al estado local o al volcado («otro servidor sigue escribiendo en esta réplica»), una segunda confirmación (U5). El servidor anterior, si sigue vivo, falla su siguiente sesión con `remote_taken_over` y deshabilita el Destino; sus confirmaciones posteriores se ignoran.
5. **Nodos sueltos desde la PWA** (U3):
   - **Quién**:
     - Restaura un Nodo de la réplica quien tenga `restore` **y** `read` efectivos sobre él, si sigue existiendo en el servidor (activo o en su papelera).
     - Si está **purgado**, valen los permisos efectivos de su antepasado más cercano que sigue existiendo, pero solo si en la cadena purgada no había ACE propias según el manifiesto; si las había, o no queda ningún antepasado, **solo el superadmin**. Así no se reevalúan con certeza falsa permisos que ya no existen.
     - El superadmin explora y restaura todo con sus bases en Sesión `Pwa`, auditado como `storage.superadmin.access`.
   - **Explorar**: el estado de réplica de un Destino S3 (Espacios, carpetas, ficheros y Versiones, incluidos los que están en la papelera remota o ya no existen en el servidor), filtrado por esa regla con la del `404`.
   - **Restaurar**: un fichero, una Versión o una carpeta, a una carpeta de un Espacio.
   - **Cómo lo hace un trabajo en segundo plano**:
     - vuelve a autorizar en cada lote;
     - **siempre descarga y descifra** el contenido de la réplica y comprueba el hash antes de guardarlo, nunca lo reutiliza por hash aunque esté en el servidor;
     - crea los Nodos y Versiones con las reglas de siempre: `write` sobre la carpeta de destino, cuota del Espacio y del usuario, conflictos de nombre con sufijo «(restaurado)».
   - Las Versiones restauradas son nuevas (no se reescribe la historia).

## Consecuencias
- Positivas:
  - Una réplica sirve aunque el servidor haya desaparecido: completa con volcado, o por Nodos desde un servidor nuevo.
  - Los usuarios recuperan sus propios ficheros sin depender del superadmin, con los permisos de siempre y sin poder usar el servidor para obtener contenidos que no les corresponden.
  - Los simulacros de recuperación no tocan la réplica ni el servidor original.
  - La reconstrucción desde la nube es el mismo flujo probado de E10.
  - Dos servidores no escriben a la vez en la misma réplica.
- Negativas:
  - Reconstruir o restaurar desde la nube descarga el contenido (coste de salida del proveedor), también cuando el Blob ya estaba en el servidor.
  - Un Nodo purgado con ACE propias solo lo restaura el superadmin.
  - Tras restaurar, hay que volver a introducir credenciales y kit, y aceptar una Ejecución manual por vínculo.
  - El servidor relevado deja de replicar sin que nadie lo apague; se avisa y se audita.
- Implementación: [replication.md §18](../modules/replication.md#18-ampliaciones-de-e11-réplica-a-s3) e issues de [11-replica](../../issues/README.md#e11-réplica-11-replica).

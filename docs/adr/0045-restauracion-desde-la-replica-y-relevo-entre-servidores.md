# ADR-0045: Restauración desde la réplica: reconstrucción completa, Nodos sueltos y relevo entre servidores

- Estado: Aceptado (la reconstrucción completa desde la nube con el kit y la restauración de Nodos sueltos desde la PWA son decisión del usuario del 2026-11-23, entrevista de E11; el mecanismo, la conexión de una réplica existente y el relevo son propuesta del agente)
- Fecha: 2026-11-23
- Complementa a [ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) (amplía la reconstrucción a una réplica cifrada), a [ADR-0043](0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) y a [ADR-0044](0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md). No sustituye ni cambia la decisión de ninguno

## Contexto y problema
[ADR-0042](0042-volcado-de-la-base-de-datos-sin-secretos-y-reconstruccion-del-servidor.md) define `restore-from-export`, que reconstruye un servidor desde un disco con volcado. Decisiones del usuario en la entrevista de E11 (2026-11-23):
- **Reconstrucción completa desde la nube**, reutilizando y ampliando el comando de E10, con el kit de recuperación.
- **Restaurar Nodos sueltos** (un fichero o una carpeta perdidos en el servidor) **desde la PWA** a un Espacio, desde la réplica, con las reglas de autorización y cuota de restauración existentes.

Faltaba decidir cómo se usa una réplica cuando el servidor que la creó ya no existe (alcance parcial, sin volcado), qué pasa con los Destinos S3 tras cualquier reconstrucción (el anillo de Data Protection no viaja, así que sus credenciales y su clave son ilegibles) y cómo se evita que dos servidores escriban a la vez en la misma réplica.

## Opciones consideradas
- **Reconstrucción**: (A) un comando aparte; (B) **el mismo flujo de E10 con dos orígenes** (disco o réplica) detrás de una interfaz común, y un comando `restore-from-replica`.
- **Réplicas sin servidor**: (A) solo con volcado (alcance «servidor completo»); (B) **«conectar una réplica existente»** desde un servidor nuevo, con el kit, que reconstruye el estado de réplica desde el manifiesto y permite restaurar sus Nodos desde la PWA.
- **Quién restaura Nodos**: (A) cualquier usuario con `read` sobre el original; (B) **el superadmin en su Sesión `Pwa`**, porque los Destinos S3 son de la instancia y la ACL del manifiesto es informativa.

## Decisión
1. **`devicecloud-server restore-from-replica`** (comando del contenedor, como `restore-from-export`), con el endpoint, la región, el contenedor del proveedor, el prefijo y el estilo de direcciones como opciones; las credenciales por variables de entorno y el **kit por fichero o entrada estándar** (nunca en la línea de órdenes).
   - Valida el kit contra el marcador y el objeto `keycheck`, elige la última confirmación con volcado (u otra que se indique) y descarga el volcado descifrándolo y comprobando su suma.
   - Sigue los pasos de E10: comprobaciones de destino vacío y versiones, `pg_restore`, migraciones, importación de los Blobs que referencia el volcado (descifrados y comprobados), reconciliación de lo que falte y pasos de reinicio.
   - Es reanudable con el mismo progreso de E10, que guarda además el tipo de origen. Con `--dry-run` solo comprueba e informa.
   - La reconstrucción **no guarda** ni la clave ni las credenciales en el servidor nuevo.
2. **Tras cualquier reconstrucción** (desde un disco o desde la réplica), los Destinos S3 quedan `Disabled(server_restored)`, sin secretos legibles y con la **reconciliación pendiente**. El superadmin los **reconecta** desde la PWA con las credenciales y el kit, tras reautenticarse (`replica_key`). La reconexión comprueba el kit contra la comprobación guardada, reconcilia y **exige una Ejecución manual** de cada vínculo antes de que vuelvan las automáticas. La PWA avisa de cuántos elementos de la réplica, más recientes que el volcado, pasarán a la papelera remota, donde se pueden restaurar durante sus días de papelera.
3. **Conectar una réplica existente** (un servidor nuevo sin volcado, o una réplica de alcance parcial): alta de un Destino S3 en modo «conectar» con el kit en lugar de una clave nueva. Reconstruye el estado de réplica desde la última instantánea y el diario del manifiesto. Sus vínculos quedan **separados**: sin raíz en este servidor y sin Ejecuciones, pero sus Nodos se pueden restaurar. Al quitar un vínculo separado, lo suyo pasa a la papelera remota.
4. **Relevo**: conectar o reconectar reescribe el identificador de registro del marcador remoto, tras una confirmación explícita si el marcador era de otra instancia. El servidor anterior, si sigue vivo, falla su siguiente sesión con `remote_taken_over` y deshabilita el Destino. Es la respuesta al caso «servidor original vivo y servidor reconstruido con el mismo `InstanceId`».
5. **Nodos sueltos desde la PWA**: el superadmin en su Sesión `Pwa` explora el estado de réplica de un Destino S3 (Espacios, carpetas, ficheros y Versiones, incluidos los que están en la papelera remota o ya no existen en el servidor) y restaura un fichero, una Versión o una carpeta a una carpeta de un Espacio.
   - Lo hace un trabajo en segundo plano que reutiliza el contenido si el Blob ya está en el servidor.
   - Si no, descarga, descifra y comprueba el hash antes de guardarlo.
   - Crea los Nodos y Versiones con las reglas de siempre: `write` sobre la carpeta de destino, cuota del Espacio y del usuario, conflictos de nombre con sufijo «(restaurado)».
   - Las Versiones restauradas son nuevas (no se reescribe la historia). Los usuarios sin rol de superadmin no restauran desde la réplica (pregunta abierta Q132).

## Consecuencias
- Positivas:
  - Una réplica sirve aunque el servidor haya desaparecido: completa con volcado, o por Nodos desde un servidor nuevo.
  - La reconstrucción desde la nube es el mismo flujo probado de E10.
  - Dos servidores no escriben a la vez en la misma réplica.
- Negativas:
  - Reconstruir desde la nube descarga todo el contenido (coste de salida del proveedor).
  - Tras restaurar, hay que volver a introducir credenciales y kit, y aceptar una Ejecución manual por vínculo.
  - El servidor relevado deja de replicar sin que nadie lo apague; se avisa y se audita.
- Implementación: [replication.md §18](../modules/replication.md#18-ampliaciones-de-e11-réplica-a-s3) e issues de [11-replica](../../issues/README.md#e11-réplica-11-replica).

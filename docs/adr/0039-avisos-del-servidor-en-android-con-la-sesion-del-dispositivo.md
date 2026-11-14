# ADR-0039: Avisos del servidor en Android con la Sesión del Dispositivo, limitados a su canal

- Estado: Aceptado (decisión del usuario U3, 2026-11-14, revisión del PR #20; resuelve [Q120](../research/04-handoff-especificador.md#preguntas-abiertas))
- Fecha: 2026-11-11 (aceptado el 2026-11-14)
- Amplía la lista de rutas que admite una Sesión `Device` según la decisión U1 de E6 (revisión del PR #14)
- Complementa a [ADR-0020](0020-notificaciones.md), [ADR-0033](0033-app-android-pwa-empaquetada-y-credencial-del-dispositivo-en-el-plugin.md) y [ADR-0038](0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md) (no los sustituye ni cambia su decisión)

## Contexto y problema
El usuario decidió (2026-11-11) que la app Android no use UnifiedPush ni FCM: el plugin consulta los avisos del servidor con WorkManager (como mínimo cada 15 min) y al abrir la app. Con la app cerrada solo corre el plugin, que tiene la credencial del **Dispositivo** (ADR-0033) y no la Sesión `Pwa` del usuario. Desde E6 (U1) la API REST de Nodos y Storage está cerrada a las Sesiones `Device`, y la Sesión `Device` no ejerce acciones de usuario (Q49). El usuario pidió decidir de forma conservadora con qué credencial consulta el plugin los avisos del usuario.

## Opciones consideradas
- **A.** Que el plugin use la Sesión `Pwa` del WebView: no existe con la app cerrada y el puente no transporta tokens (ADR-0033). Descartada.
- **B.** Abrir el centro de avisos del usuario a la Sesión `Device`: daría a una credencial de larga duración, guardada en el móvil, todo el historial del usuario.
- **C. Un *feed* propio del canal Android con la Sesión `Device`**: el usuario crea, desde la PWA con su Sesión `Pwa`, un canal Android ligado a **un** Dispositivo suyo y elige qué tipos recibe; el plugin solo lee y acusa las entregas pendientes **de ese canal**.
- **D.** Una credencial nueva solo para avisos, emitida al crear el canal.

## Decisión
**Opción C** (propuesta del agente, conservadora; **aceptada por el usuario** el 2026-11-14, U3):
- `GET /api/notifications/device-feed` y `POST /api/notifications/device-feed/ack` solo aceptan **Sesión `Device`** (política de E4) y actúan sobre el canal Android del Dispositivo del *claim* `dc_device`. Ninguna otra API de Notifications acepta la Sesión `Device`: le responden `403 session_kind_not_allowed`, el mismo código que E6 usa en las rutas cerradas a los Dispositivos.
- **Ampliación de U1 de E6**: estas dos rutas se añaden a la lista de rutas que admite una Sesión `Device` ([storage.md §13.1](../modules/storage.md#131-api-rest-de-storage-cerrada-a-las-sesiones-device-u1), [authorization.md §15](../modules/authorization.md#15-ampliaciones-de-e6), issue 0217); la prueba de tabla de rutas la amplía el issue 0334.
- El *feed* solo devuelve entregas creadas para ese canal: tipo, gravedad, título y resumen mínimos y una **ruta de la lista cerrada** del plugin con identificadores UUID, nunca una URL. No da acceso al centro de avisos, ni a marcar leído, ni a la configuración.
- Solo Dispositivos `Android` y `Active` del propio usuario; revocar el Dispositivo borra su canal. Las entregas sin acusar caducan.
- Los avisos de backup y de revinculación **de ese mismo Dispositivo** no se le entregan: ya los genera el motor localmente (E7).

La decisión cambia una decisión anterior del usuario (U1 de E6: la Sesión `Device` solo usa el protocolo de backup y el de restauración), por eso se registra en un ADR aceptado y se anota en los documentos y el issue de U1.

## Consecuencias
- Positivas: no hace falta credencial nueva ni abrir la API REST a los Dispositivos; lo que puede leer una credencial de Dispositivo robada se limita a avisos mínimos que el usuario eligió para ese móvil.
- Negativas: quien tenga la credencial del Dispositivo (root, ADR-0033) puede leer y acusar esos avisos, y con ello impedir que se muestren; se acepta porque el contenido es mínimo y el aviso sigue en el centro de avisos. Hasta 15 minutos de retraso (o más en Doze); para inmediatez, ntfy.
- Implementación: [notifications.md §9](../modules/notifications.md#9-canal-android) y [app-android.md §19](../modules/app-android.md#19-ampliaciones-de-e9); issues 0334, 0340 y 0341, con nota de cambio en 0217.

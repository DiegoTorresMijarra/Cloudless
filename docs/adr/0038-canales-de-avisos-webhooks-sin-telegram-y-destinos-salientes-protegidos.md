# ADR-0038: Canales de avisos, webhooks sin Telegram y destinos salientes protegidos

- Estado: Aceptado (salvo «solo `https`» y la lista cerrada de servicios push del punto 2, provisionales hasta Q121 y Q122)
- Fecha: 2026-11-11 (precisado en la revisión del PR #20, 2026-11-14)
- Precisa [ADR-0020](0020-notificaciones.md) y lo **sustituye solo** en dos puntos: los webhooks de **Telegram** (fuera del MVP) y la evaluación de **UnifiedPush** en el plugin (descartada). El resto de ADR-0020 sigue vigente. Complementa a [ADR-0027](0027-frontal-pwa-con-tailwind-y-angular-cdk.md) (el *service worker* también recibe Web Push, sin cachear datos) y a [ADR-0029](0029-ajustes-de-negocio-en-base-de-datos.md) (la lista permitida es un ajuste de negocio)

## Contexto y problema
[ADR-0020](0020-notificaciones.md) (`Propuesto`) decide el módulo Notifications con el puerto `INotificationChannel` y tres canales: Web Push (VAPID), notificación local en Android por consulta periódica y webhooks con plantillas para ntfy y Telegram más un JSON genérico firmado con HMAC. Dejaba abierta la integración de UnifiedPush y no decía nada de qué destinos puede alcanzar el servidor al enviar un webhook.

En la entrevista de E9 (2026-11-11) el usuario confirmó lo principal y decidió además:
- **Sin Telegram** en el MVP: ntfy con plantilla y JSON genérico firmado con HMAC (Gotify, Home Assistant…).
- **Sin UnifiedPush**: el plugin consulta con WorkManager (mínimo 15 min) y al abrir la app; quien quiera inmediatez usa el webhook de ntfy.
- **Destinos de los webhooks**: por defecto solo `https` públicos. Las direcciones privadas, locales o de *loopback* solo si el superadmin las añade a una **lista permitida**, que es un ajuste de negocio. La resolución DNS se valida en cada envío (contra el *DNS rebinding*) y no se siguen redirecciones.
- **Contenido mínimo con enlace**, cola en base de datos con reintentos y desactivación del canal, centro de avisos en la PWA con 30 días de historial, canales del sistema para el superadmin sin datos de ficheros ajenos.

Un webhook configurado por un usuario es una petición que el servidor hace a una URL elegida por ese usuario: sin reglas, es una vía de SSRF hacia la red de casa, los servicios del propio contenedor o los metadatos de una nube. La decisión cruza Notifications, Settings y la PWA, por eso se registra en un ADR.

## Opciones consideradas
- **A.** Mantener ADR-0020 tal cual (Telegram incluido, UnifiedPush por evaluar) y dejar los destinos sin restringir.
- **B. Precisar ADR-0020** con las decisiones del usuario: sin Telegram ni UnifiedPush, destinos salientes protegidos con lista permitida del superadmin, contenido mínimo y cola persistente.
- **C.** Sustituir ADR-0020 entero por uno nuevo.

## Decisión
**Opción B.** ADR-0020 pasa a `Aceptado` (solo cambia su línea de estado): su decisión central la confirmó el usuario. Este ADR lo precisa:

1. **Canales**: Web Push (VAPID) para la PWA en navegador y escritorio; canal **Android** por consulta del plugin ([ADR-0039](0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md)); **webhooks** con plantilla **ntfy** y **JSON genérico firmado con HMAC-SHA256** con marca de tiempo. Sin Telegram, sin correo, sin UnifiedPush ni FCM propio. Configurables por usuario y por tipo de aviso.
2. **Destinos salientes** (webhooks y también los *endpoints* de Web Push):
   - Solo `https` (**provisional, pendiente de [Q121](../research/04-handoff-especificador.md#preguntas-abiertas)**: si se admite `http` para la lista permitida, se registrará sin cambiar el resto de este punto). Sin credenciales en la URL. Se rechazan las formas numéricas no canónicas de una IP.
   - Cada envío resuelve el nombre, valida **todas** las direcciones obtenidas y se conecta a una dirección validada, nunca otra vez al nombre. Sin proxy del sistema y **sin seguir redirecciones**.
   - Por defecto solo direcciones **públicas** y el puerto 443. Las privadas, CGNAT, ULA y *loopback* solo si están en la **lista permitida** (`Notifications:WebhookPrivateAllowlist`, entradas CIDR con sus puertos), que edita el superadmin en su Sesión `Pwa` como ajuste de negocio. Las direcciones no especificadas, de difusión, multidifusión, de enlace local (incluidos los metadatos de nube) y reservadas no se pueden permitir nunca. Las IPv6 que llevan una IPv4 dentro (mapeadas, NAT64, 6to4) se evalúan por esa IPv4; Teredo se rechaza.
   - La lista permitida **nunca** alcanza los servicios propios del despliegue (base de datos y motor de Blobs, con las direcciones calculadas desde la configuración): decisión del usuario U4, 2026-11-14, revisión del PR #20.
   - Cada envío abre conexión nueva, sin reutilizar conexiones del grupo, para que la validación se aplique siempre a la dirección conectada (B1 de la revisión).
   - La lista permitida **no** se aplica a Web Push: sus *endpoints* tienen que ser públicos y de un servicio push conocido (la **lista cerrada** de servicios push es **provisional, pendiente de [Q122](../research/04-handoff-especificador.md#preguntas-abiertas)**).
3. **Secretos**: el secreto HMAC lo genera el servidor, se muestra **una vez** y se guarda protegido con Data Protection (hay que poder firmar). La rotación mantiene la firma con el secreto anterior durante un tiempo de solape. La URL de un webhook y el token de ntfy se tratan como secretos: no se muestran enteros, no se registran en logs ni en la auditoría (solo el host).
4. **Contenido**: tipo de aviso y un resumen generado por el servidor con plantillas cerradas, sin nombres de ficheros ni rutas, sin texto escrito por una IA y con un **enlace profundo** a la PWA de una lista cerrada de rutas, sin tokens. Los avisos de aprobación **nunca** permiten aprobar desde el mensaje (ADR-0020).
4 bis. **Nombres en los webhooks públicos** (decisión del usuario U2, 2026-11-14, resuelve Q126): «Ocultar nombres» viene activado por defecto en los webhooks hacia destinos públicos y desactivado en Web Push, en Android y en los destinos de la lista permitida; el usuario lo cambia por canal.
5. **Fiabilidad**: cola de entregas en PostgreSQL que sobrevive a reinicios, reintentos con espera creciente durante unas horas y desactivación del canal tras varios fallos seguidos, con aviso en la PWA. Entrega al menos una vez con un identificador de entrega para deduplicar. Una **reconciliación periódica** recrea, de forma idempotente, los avisos de los estados vigentes que se perdieran entre el commit de origen y el manejador (decisión del usuario U1, 2026-11-14).
6. **Centro de avisos** en la PWA con contador de no leídas e historial de 30 días; es también la fuente del canal Android.
7. **Avisos del sistema**: solo para los superadmins (disco del almacén o del staging casi lleno, mantenimiento fallido, Jobs atrasados de cualquier Dispositivo), con recuentos y sin datos de ficheros ajenos. Cada usuario solo recibe lo suyo. Configurar canales exige Sesión `Pwa` ([ADR-0025](0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)).
8. **Service worker**: la PWA usa el de Angular también para recibir Web Push y mostrar la notificación; sigue sin cachear respuestas de la API ni contenido ([ADR-0027](0027-frontal-pwa-con-tailwind-y-angular-cdk.md)).

El detalle (catálogo de tipos, cifras, plantillas, API) está en [notifications.md](../modules/notifications.md); las cifras son propuestas locales y no cambian este ADR.

## Consecuencias
- Positivas:
  - Un usuario no puede usar un webhook para llegar a la red de casa ni a los servicios del contenedor sin que el superadmin lo haya permitido de forma explícita, ni con un nombre que cambie de dirección entre la validación y la conexión.
  - Sin dependencias de terceros más allá del servicio push del navegador y del servicio de webhooks que elija el usuario.
  - La cola persistente y la desactivación de canales rotos evitan perder avisos en un reinicio y reintentar para siempre.
- Negativas:
  - Un ntfy o un Home Assistant de casa sin TLS no sirve: necesitan `https` (pregunta abierta [Q121](../research/04-handoff-especificador.md#preguntas-abiertas)).
  - Gotify no acepta el JSON genérico sin un intermediario ([Q125](../research/04-handoff-especificador.md#preguntas-abiertas)).
  - Las entregas pueden duplicarse tras una caída; el receptor deduplica con el identificador de entrega.
  - Los secretos protegidos con Data Protection dependen del anillo en PostgreSQL (Q28); E10 decide cómo entra en el dump.
- Implementación: [notifications.md](../modules/notifications.md) e issues de [09-notificaciones](../../issues/README.md#e9-notificaciones-09-notificaciones).

# ADR-0020: Notificaciones — Web Push, notificación local Android y webhooks

- Estado: Aceptado (precisado por [ADR-0038](0038-canales-de-avisos-webhooks-sin-telegram-y-destinos-salientes-protegidos.md), que lo sustituye solo en Telegram y UnifiedPush, y por [ADR-0039](0039-avisos-del-servidor-en-android-con-la-sesion-del-dispositivo.md))
- Fecha: 2026-11-04

## Contexto y problema
Hay que avisar de aprobaciones pendientes de la IA ([ADR-0009](0009-servidor-mcp.md)), fallos de backup, exports completados, disco lleno y cuotas superadas. La app Android se instala por APK, sin Google Play ([ADR-0010](0010-agente-android-capacitor.md)), y el servidor es doméstico.

## Opciones consideradas
- Firebase Cloud Messaging: requiere proyecto en Google y Google Play Services en el móvil; añade dependencia de un tercero.
- **Web Push (VAPID)** para la PWA.
- **Notificación local** generada por el plugin Kotlin.
- **Webhooks salientes** genéricos (ntfy, Telegram, Gotify, Home Assistant…).
- Correo SMTP (descartado por el usuario para el MVP).

## Decisión
Módulo **Notifications** con puerto `INotificationChannel` y canales configurables por usuario y por tipo de evento:
1. **Web Push (VAPID)** para la PWA en navegador y desktop, sin servicios de terceros más allá del servicio push del navegador.
2. **Android**: el plugin Kotlin muestra **notificaciones locales**:
   - Para eventos de sus propios backups, al terminar cada ejecución.
   - Para aprobaciones y avisos del servidor, mediante una consulta periódica ligera con WorkManager (mínimo 15 min) y una consulta inmediata al abrir la app.
   - Si se necesita inmediatez, se recomienda el webhook a **ntfy**: su app Android recibe push sin FCM (UnifiedPush). Evaluar si integrar UnifiedPush directamente en el plugin.
3. **Webhooks** con plantillas: ntfy y Telegram con formato predefinido; genérico JSON firmado con HMAC para el resto.
- Las notificaciones de aprobación incluyen un enlace profundo a la solicitud en la PWA. Nunca permiten aprobar desde el propio mensaje del webhook (evita aprobaciones por canales menos seguros).

## Consecuencias
- Positivas: sin dependencia de Google ni Firebase; encaja con el despliegue doméstico.
- Negativas: en Android, sin ntfy/UnifiedPush las alertas del servidor pueden llegar con hasta unos 15 minutos de retraso.

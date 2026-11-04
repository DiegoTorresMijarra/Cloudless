# ADR-0010: Agente Android — Capacitor + plugin Kotlin (WorkManager, SAF)

- Estado: Propuesto
- Fecha: 2026-11-04

## Contexto y problema
Una PWA no puede leer carpetas del móvil en segundo plano ni programar tareas fiables. Se necesita backup programado de carpetas, rutas o ficheros concretos.

## Decisión
- **Distribución: instalación directa (APK firmado), sin Google Play.** Las políticas de Play sobre permisos no aplican, aunque las restricciones del sistema Android sí.
- App Android = PWA Angular empaquetada con **Capacitor 8** (target API 36).
- **Plugin Kotlin propio `devicecloud-backup`** que contiene el motor de backup completo:
  - Selección de orígenes con **SAF** (`ACTION_OPEN_DOCUMENT_TREE` + permisos persistentes) y selección de ficheros sueltos.
  - **Acceso a todos los archivos** (`MANAGE_EXTERNAL_STORAGE`) como opción ofrecida en la configuración inicial: el usuario la activa en Ajustes del sistema y permite elegir rutas directas sin el límite de permisos persistentes de SAF. SAF sigue siendo el mecanismo si el usuario no la concede.
  - `READ_MEDIA_IMAGES/VIDEO` permitidos para la copia de la cámara vía MediaStore.
  - **Actualización de la app**: el servidor publica el APK firmado de la versión compatible; la app avisa de nuevas versiones y lanza el instalador del sistema (requiere permiso "instalar apps desconocidas"). La clave de firma se custodia fuera del repo.
  - Índice local en SQLite, hashing SHA-256 en streaming y cliente **tus** con reanudación.
  - Programación con **WorkManager** (periodicidad mínima de 15 min; restricciones configurables: solo Wi-Fi, solo cargando).
  - Subidas largas en servicio en primer plano `dataSync` (límite de 6 h/24 h en Android 15+); evaluar **UIDT** para la primera copia grande lanzada manualmente.
- Angular solo configura jobs y muestra estado a través del puente del plugin; el motor funciona con la app cerrada.
- El protocolo (manifiestos, tus, códigos de respuesta) es el mismo que usa el agente PC.

## Consecuencias
- Positivas: backup real en segundo plano; una sola UI.
- Negativas: código Kotlin a mantener; las limitaciones del sistema (Doze, límites de FGS) obligan a diseñar reanudaciones; sin Play hay que resolver la distribución y actualización del APK y la custodia de la clave de firma.

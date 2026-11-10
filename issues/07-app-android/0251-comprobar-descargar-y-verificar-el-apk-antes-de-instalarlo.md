---
id: 0251
titulo: Comprobar, descargar y verificar el certificado del APK antes de lanzar el instalador del sistema
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0221, 0230, 0246]
estado: pendiente
---

## Contexto
Decisión del usuario: el servidor publica el APK de la versión compatible; la app avisa y, antes de lanzar el instalador del sistema, comprueba que el certificado de firma del APK descargado coincide con el suyo; requiere el permiso de instalar apps desconocidas; sin autoactualización silenciosa. Ver [app-android.md §11](../../docs/modules/app-android.md#11-actualización-del-apk).

## Alcance
- Comprobación al arrancar y cada 24 h en el tick: paquete `devicecloud-android`/`android`/`apk` con versión mayor → `StatusNote`, aviso en `/this-device` y notificación en `app_updates` (una por versión).
- `downloadUpdate`: descarga con la Sesión `Device` a `noBackupFilesDir/updates/`, reanudable con `Range`; SHA-256 del catálogo (`update_hash_mismatch`).
- `UpdateInstaller.inspectApk` y la verificación: mismo `packageName`, mismo conjunto de certificados de firma (con historial de rotación), `versionCode` mayor, `minSdk` admitido; si falla, `update_signature_mismatch` (o el motivo), borrar el fichero y registrarlo.
- `installUpdate` con confirmación nativa: sin `canRequestPackageInstalls()`, explicación y `ACTION_MANAGE_UNKNOWN_APP_SOURCES`; después sesión de `PackageInstaller` con el fichero verificado. Permiso `REQUEST_INSTALL_PACKAGES`.
- `426`: el motor deja de sincronizar y solo consulta el catálogo.

## Fuera de alcance
- Construir y publicar el APK (0252). Verificar minisign en la app (no se hace, app-android.md §11).

## Criterios de aceptación
```gherkin
Escenario: actualización correcta
  Dado la app 1.0.0 y el catálogo con el APK 1.1.0 firmado con la misma clave
  Cuando el usuario pulsa «Descargar» e «Instalar» y acepta el diálogo del sistema
  Entonces se instala la 1.1.0 y el motor continúa con su estado

Escenario: error, APK firmado con otra clave
  Dado un APK 1.1.0 con el mismo paquete pero firmado con otra clave y su sha256 correcto en el catálogo
  Cuando termina la descarga
  Entonces la app no lanza el instalador, borra el fichero, muestra «El APK descargado no está firmado con la misma clave que esta app: no se instala» y lo registra

Escenario: error, descarga corrupta
  Dado un APK cuyo SHA-256 no coincide con el del catálogo
  Cuando termina la descarga
  Entonces responde update_hash_mismatch y no se verifica ni se instala

Escenario: permiso denegado a instalar apps desconocidas
  Dado la app sin el permiso de instalar apps desconocidas
  Cuando el usuario pulsa «Instalar»
  Entonces la app explica el permiso y abre los Ajustes; no instala nada hasta que se conceda

Escenario: versión no mayor
  Dado un APK con un versionCode igual al instalado
  Cuando se verifica
  Entonces se rechaza y no se lanza el instalador

Escenario: protocolo no admitido
  Dado el servidor responde 426 al motor
  Cuando ocurre
  Entonces el motor deja de sincronizar, avisa «Actualiza la app» y sigue consultando el catálogo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Decisión de actualización y verificación con un `UpdateInstaller` simulado |
| Contrato | Suite de `UpdateInstaller` en el emulador con APK de prueba firmados con dos claves |
| Integración (emulador) | Instalación real con `PackageInstaller` y UI Automator; APK con otra clave rechazado antes del instalador |

## Notas de diseño
- El fichero verificado vive en el almacenamiento privado de la app y se copia a la sesión del instalador sin volver a descargarlo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

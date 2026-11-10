---
id: 0224
titulo: Crear el proyecto Android con Capacitor 8, sus módulos Gradle y sus reglas de dependencia
epica: E7 App Android
tipo: chore
tamaño: M
adrs: [ADR-0002, ADR-0003, ADR-0010, ADR-0017, ADR-0033]
depende_de: [0152]
estado: pendiente
---

## Contexto
La PWA de E5 no tiene Capacitor (Fase 0). E7 la empaqueta con Capacitor 8 (target API 36, mínimo API 29) y añade el plugin `devicecloud-backup` con el motor. Ver [app-android.md §2](../../docs/modules/app-android.md#2-arquitectura-de-la-app-y-del-plugin).

## Alcance
- Capacitor 8 en `src/Web/devicecloud-pwa` (`@capacitor/core`, `@capacitor/cli`, `@capacitor/android`) y el proyecto `android/` con tres módulos: `:engine` (Kotlin/JVM sin el SDK de Android), `:devicecloud-backup` (biblioteca Android, plugin `DeviceCloudBackup` vacío) y `:app` (`applicationId` `app.devicecloud.android`, `minSdk` 29, `targetSdk` 36).
- Configuración `android` del build de Angular y `npx cap sync android`.
- Catálogo de versiones de Gradle (`libs.versions.toml`) con las dependencias de [app-android.md §2.5](../../docs/modules/app-android.md#25-dependencias-q105) (Q105) y `android/dependency-allowlist.txt`; tarea `checkDependencyAllowlist` que falla si un módulo resuelve una dependencia fuera de la lista. En `:engine`: OkHttp, `kotlinx-coroutines-core` (declarada de forma explícita) y `org.json:json` como `compileOnly` y `testImplementation`, para que el APK use el `org.json` de Android sin duplicar clases (decisión del usuario U4, 2026-11-10).
- `capacitor.config` con `CapacitorHttp` y `CapacitorCookies` desactivados (revisión del PR #16, N1).
- Reglas de §2.2: `:engine` sin Android; prueba que recorre los fuentes y falla si un paquete de `platform` importa Capacitor o `WebView`, o si un tipo de `bridge` tiene un campo con un nombre prohibido (`token`, `refresh`, `credential`, `secret`, `password`).
- Prueba de estructura de la PWA (0152): solo `shared/native` importa `@capacitor/*`.
- *Job* `android` en la CI (`ubuntu-latest`): JDK, SDK de Android, `./gradlew check` (compilación, tests JVM y Robolectric, lista de dependencias) y `assembleDebug`.

## Fuera de alcance
- Lógica del motor (0225 en adelante), CSP y concha (0244), emulador en la CI (0254), firma de publicación (0252).

## Criterios de aceptación
```gherkin
Escenario: el proyecto compila
  Dado el repositorio con la PWA construida en la configuración android
  Cuando la CI ejecuta ./gradlew check assembleDebug
  Entonces termina en verde y genera un APK de depuración con minSdk 29 y targetSdk 36

Escenario: error, el motor importa Android
  Dado una clase de :engine que importa android.content.Context
  Cuando se compila
  Entonces la compilación falla

Escenario: error, dependencia no aprobada
  Dado que alguien añade com.squareup.moshi:moshi a :engine
  Cuando la CI ejecuta checkDependencyAllowlist
  Entonces falla e indica el módulo y la dependencia

Escenario: org.json no entra en el APK
  Dado :engine con org.json:json como compileOnly
  Cuando se construye el APK
  Entonces el APK no contiene las clases del artefacto org.json y los tests JVM de :engine las encuentran

Escenario: permiso denegado al puente para exponer secretos
  Dado un DTO del paquete bridge con un campo refreshToken
  Cuando se ejecutan las pruebas de arquitectura del plugin
  Entonces fallan e indican el campo

Escenario: error, un adaptador importa Capacitor
  Dado una clase de app.devicecloud.backup.platform que importa com.getcapacitor.Plugin
  Cuando se ejecutan las pruebas de arquitectura del plugin
  Entonces fallan

Escenario: la PWA del navegador no cambia
  Dado el build normal de la PWA
  Cuando se construye y se ejecutan sus tests
  Entonces no incluye Capacitor en el bundle del navegador y la prueba de estructura pasa
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Arquitectura | Reglas de §2.2 (pruebas que recorren los fuentes) y lista de dependencias |
| CI | *Job* `android` en verde; el *job* `frontend` sigue igual |

## Notas de diseño
- Organización de módulos y `applicationId`: decisiones locales de app-android.md §2.1.
- Sin acciones de terceros en la CI para el SDK (Q105); se usa `sdkmanager` con versiones fijadas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

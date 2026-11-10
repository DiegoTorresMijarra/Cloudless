---
id: 0236
titulo: Implementar las condiciones de red y energía, la exención de batería, los canales de notificación y el entorno de la app
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0020, ADR-0033]
depende_de: [0227]
estado: pendiente
---

## Contexto
Decisiones del usuario: «solo Wi-Fi» y «solo cargando» de la pauta; exención de batería opcional; notificaciones locales con canales configurables. Ver [app-android.md §7.2, §7.4 y §10](../../docs/modules/app-android.md#7-ejecución-en-segundo-plano).

## Alcance
- `AndroidDeviceConditions`: red no medida (`NET_CAPABILITY_NOT_METERED` de la red por defecto), enchufado (`EXTRA_PLUGGED`), exención (`isIgnoringBatteryOptimizations`), Doze o ahorro (`isDeviceIdleMode`, `isPowerSaveMode`); `Unknown` cuando el sistema no da el dato.
- `AndroidNotifier`: canales `backup_progress`, `backup_alerts` y `app_updates` con sus importancias, `VISIBILITY_PRIVATE` con versión pública sin detalles, y la notificación del servicio en primer plano; `clear` por tipo y clave.
- `AndroidAppEnvironment` (versión, `versionCode`, ABI principal mapeada a `arm64`/`x64`/`arm`/`x86`, API, rutas) y `AndroidEngineClock` (`SystemClock.elapsedRealtime`).
- Suites de contrato de `DeviceConditions` con Robolectric.

## Fuera de alcance
- Cuándo se avisa (0250). Pedir la exención y el permiso de notificaciones desde la PWA (0249).

## Criterios de aceptación
```gherkin
Escenario: red no medida
  Dado el emulador en una Wi-Fi marcada como no medida
  Cuando se consulta unmeteredNetwork
  Entonces devuelve Met

Escenario: red medida
  Dado datos móviles
  Cuando se consulta unmeteredNetwork
  Entonces devuelve NotMet

Escenario: sin dato de energía
  Dado un emulador sin información de batería
  Cuando se consulta externalPower
  Entonces devuelve Unknown

Escenario: permiso denegado de notificaciones
  Dado Android 13+ con POST_NOTIFICATIONS denegado
  Cuando el motor emite un aviso
  Entonces no falla, no se muestra y el estado lo indica

Escenario: notificación en la pantalla bloqueada
  Dado un aviso de Ejecución fallida del Job "Fotos"
  Cuando se muestra con la pantalla bloqueada
  Entonces la versión pública no contiene el nombre del Job ni rutas

Escenario: error, canal desactivado por el usuario
  Dado el canal backup_alerts desactivado en Ajustes
  Cuando el motor emite un aviso
  Entonces no se muestra y el resto de canales sigue funcionando
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `DeviceConditions` con Robolectric (*shadows* de conectividad y batería) |
| Unidad (Robolectric) | Canales, visibilidad, mapeo de ABI |
| Integración (emulador) | Permiso de notificaciones denegado, canal desactivado |

## Notas de diseño
- El canal `app_updates` lo añade el agente (app-android.md §10).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

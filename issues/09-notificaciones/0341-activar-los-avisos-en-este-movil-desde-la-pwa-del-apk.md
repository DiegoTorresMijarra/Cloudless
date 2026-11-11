---
id: 0341
titulo: Activar los avisos en este móvil desde la PWA del APK
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0039, ADR-0033]
depende_de: [0249, 0338, 0340]
estado: pendiente
---

## Contexto
El canal Android lo crea la PWA del APK con la Sesión `Pwa` del usuario; el plugin solo lo consulta (ADR-0039). Ver [pwa.md §17.5](../../docs/modules/pwa.md#175-en-el-apk).

## Alcance
- En `/account/notifications` y en «Este móvil»: «Avisos en este móvil» con el `deviceId` de `getDeviceStatus`, pide `POST_NOTIFICATIONS` si falta y llama a `POST /api/notifications/channels/android`.
- El canal del móvil aparece en la lista con sus tipos; el estado de la última consulta sale de `serverNotices`.

## Fuera de alcance
- Consulta del plugin (0340).

## Criterios de aceptación
```gherkin
Escenario: activar
  Dado la app vinculada como "Móvil" de "ana"
  Cuando pulsa «Avisos en este móvil»
  Entonces se crea el canal y la lista lo muestra

Escenario: error, ya existe
  Cuando la API responde 409 channel_already_exists
  Entonces muestra «Este móvil ya tiene sus avisos activados»

Escenario: permiso denegado, el móvil copia para otra cuenta
  Dado el plugin vinculado a "pedro" y la Sesión Pwa de "ana"
  Cuando abre la pantalla
  Entonces no ofrece la opción (la API respondería 404 device_not_found)

Escenario: sin vincular
  Dado el plugin sin credencial
  Cuando abre la pantalla
  Entonces la opción está desactivada con «Vincula este móvil primero»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Con el puente simulado: vinculado, sin vincular, otra cuenta |
| E2E | Modo navegador con el puente simulado y axe |

## Notas de diseño
- En el navegador (sin puente) la opción no aparece.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

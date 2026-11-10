---
id: 0247
titulo: Vincular este móvil automáticamente desde la app, revincularlo y desvincularlo
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0010, ADR-0033]
depende_de: [0037, 0135, 0182, 0245, 0246]
estado: pendiente
---

## Contexto
Decisión del usuario: vinculación automática desde la app con la Sesión `Pwa` (la app pide el código y el plugin lo canjea al momento; el usuario solo confirma el nombre); revinculación (Q34, Q69) y `unlink` (Q101) como en E6. Ver [app-android.md §8.1, §8.4 y §8.5](../../docs/modules/app-android.md#81-vinculación-automática) y [pwa.md §15.2](../../docs/modules/pwa.md#152-pantallas-nuevas-solo-en-el-apk).

## Alcance
- Pantalla `/this-device/link`: nombre propuesto editable, `POST /api/devices/link-codes` con la Sesión `Pwa` y `link({code, deviceName})` (canje y confirmación nativa con la cuenta dueña, N11); `invalid_grant` → nuevo código y reintento sin intervención; `link_rejected` → mensaje «Se canceló: el móvil no hace copias para esa cuenta».
- Respuesta perdida (`link_outcome_unknown`), como en E6 (N10): la PWA lista los Dispositivos Android activos y sin conexión del usuario (`GET /api/devices`), marca como probable el de ese nombre vinculado hace menos de 15 min (**propuesta local**) y **elige el usuario**; «Terminar la vinculación» = `force-relink` + código de revinculación + `link` sobre el elegido.
- `relink_required`: «Revincular» con `POST /api/devices/link-codes {deviceId}`; revocado: «Vincular como Dispositivo nuevo»; aviso de Q65 («si sospechas un robo, revoca»).
- Móvil vinculado a otra cuenta que la de la Sesión `Pwa`: «Este móvil hace copias para otra cuenta», sin acciones sobre su credencial.
- Pantalla `/this-device/unlink`: «Revincular más tarde» (por defecto), «Revocar» y «Solo en este móvil».

## Fuera de alcance
- Lógica de la credencial (0229). Estado y batería (0249).

## Criterios de aceptación
```gherkin
Escenario: vinculación automática
  Dado "lucia" con Sesión Pwa en la app y el móvil sin vincular
  Cuando confirma el nombre «Pixel de Lucía» y acepta el diálogo nativo
  Entonces el Dispositivo aparece en la PWA con plataforma android y estado active, y la PWA ofrece crear el primer Job

Escenario: respuesta perdida
  Dado un canje cuya respuesta se pierde
  Cuando la app muestra la lista de Dispositivos Android sin conexión, con «Pixel de Lucía» (vinculado hace 1 min) marcado como probable, y el usuario lo elige
  Entonces «Terminar la vinculación» deja ese mismo Device activo con la credencial nueva, tras la confirmación con la cuenta dueña

Escenario: revincular tras relink_required
  Dado el móvil en relink_required
  Cuando "lucia" pulsa «Revincular»
  Entonces se conservan el deviceId, el DeviceRoot, los Jobs y el índice local

Escenario: permiso denegado, móvil de otra cuenta
  Dado el móvil vinculado como Dispositivo de "pablo" y la Sesión Pwa de "lucia"
  Cuando "lucia" abre «Este móvil»
  Entonces ve «Este móvil hace copias para otra cuenta» y no puede revincularlo ni desvincularlo; si lo intentara, el servidor respondería 404 device_not_found

Escenario: error, sin red al desvincular
  Dado el servidor inalcanzable
  Cuando "lucia" elige «Revincular más tarde»
  Entonces la app ofrece «Solo en este móvil» y avisa de que en la PWA seguirá activo

Escenario: Dispositivo revocado
  Dado el Dispositivo revocado desde la PWA del navegador
  Cuando "lucia" abre la app
  Entonces ve «Este móvil se revocó» y «Vincular como Dispositivo nuevo», que crea otro Device y empieza sin línea base
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Flujos de la pantalla con el puente simulado (feliz, `invalid_grant`, respuesta perdida, otra cuenta, revocado), axe |
| Integración (emulador) | Vinculación real contra el servidor en contenedor y diálogo nativo con UI Automator |

## Notas de diseño
- El código de vinculación solo pasa por el puente en la llamada a `link`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

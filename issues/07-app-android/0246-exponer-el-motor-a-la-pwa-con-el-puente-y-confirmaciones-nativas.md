---
id: 0246
titulo: Exponer el motor a la PWA con el puente del plugin, sin secretos y con confirmaciones nativas
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0229, 0241, 0242, 0244]
estado: pendiente
---

## Contexto
ADR-0010: Angular solo configura y muestra el estado a través del puente del plugin. Decisión del usuario: la PWA nunca ve la credencial del Dispositivo. API del puente en [app-android.md §9](../../docs/modules/app-android.md#9-puente-api-del-plugin) y reglas en [§3.5](../../docs/modules/app-android.md#35-puente-quién-puede-llamar-al-plugin).

## Alcance
- `DeviceCloudBackupPlugin` (paquete `bridge`) con los métodos de §9 que no son de otros issues: `getShellConfig`, `getDeviceStatus`, `link`, `unlink`, `refreshJobs`, `runNow`, `stopRun`, y los eventos `statusChanged`, `runProgress` y `navigate`.
- **Confirmación nativa** (`AlertDialog`) antes de `configureServer` (host) y `unlink`, y **tras el canje** de `link` con el nombre, el host y la **cuenta dueña** (revisión del PR #16, N11): si se acepta, `confirmLink`; si se rechaza o se cierra, `rejectLink` (revoca el Dispositivo) y el puente responde `link_rejected`. Al cancelar `configureServer` o `unlink`, `cancelled_by_user`.
- `runNow` y `stopRun` usan la mecánica de 0242.
- DTOs del puente sin secretos (comprobado por la prueba de 0224) y códigos de error estables.
- Envoltorio tipado en `src/app/shared/native/device-cloud-backup.ts`; en el navegador responde `notAvailable`.

## Fuera de alcance
- Pantallas que lo usan (0247–0251). Selector de orígenes (0248). Actualización (0251).

## Criterios de aceptación
```gherkin
Escenario: estado sin secretos
  Dado el móvil vinculado con una Ejecución en curso
  Cuando la PWA llama a getDeviceStatus
  Entonces recibe credentialState, Jobs, orígenes y progreso, y ningún campo contiene un token ni la credencial

Escenario: vincular con confirmación nativa
  Dado un código de vinculación válido
  Cuando la PWA llama a link con "Pixel de Lucía"
  Entonces tras el canje aparece un diálogo nativo con el nombre, el host y la cuenta «Lucía» y, al aceptar, el móvil queda vinculado y empieza a leer sus Jobs

Escenario: permiso denegado a otra cuenta en la confirmación
  Dado un código generado por otra cuenta (por ejemplo, desde un XSS)
  Cuando la PWA llama a link y el diálogo muestra la cuenta «Pablo» y el usuario la rechaza
  Entonces el Dispositivo se revoca, se borra la credencial y el puente responde link_rejected

Escenario: error, el usuario cancela la confirmación
  Dado el diálogo nativo de unlink
  Cuando el usuario pulsa «Cancelar»
  Entonces el puente responde cancelled_by_user y no se desvincula nada

Escenario: permiso denegado, la PWA no puede pasar tokens
  Dado una llamada a link con un campo extra accessToken
  Cuando el plugin la recibe
  Entonces ignora el campo y nunca lo usa ni lo guarda

Escenario: en el navegador
  Dado la PWA en un navegador de escritorio
  Cuando se llama a getDeviceStatus
  Entonces el envoltorio responde notAvailable sin errores

Escenario: progreso en vivo
  Dado una copia en curso
  Cuando avanza
  Entonces la PWA recibe eventos runProgress con fase, ficheros y bytes
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Robolectric) | Cada método con el motor simulado; confirmaciones (aceptar y cancelar); campos extra ignorados |
| Unidad (Vitest) | Envoltorio en nativo (simulado) y en el navegador |
| Integración (emulador) | Llamadas reales desde la PWA del APK y diálogos con UI Automator |

## Notas de diseño
- Firmas del puente: decisión local de app-android.md §9.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

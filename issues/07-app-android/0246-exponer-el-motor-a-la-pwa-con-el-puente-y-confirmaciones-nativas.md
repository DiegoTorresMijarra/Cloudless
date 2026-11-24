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
- `DeviceCloudBackupPlugin` (paquete `bridge`) con los métodos de §9 que no son de otros issues: `getShellConfig`, `configureServer`, `getDeviceStatus`, `link`, `unlink`, `refreshJobs`, `runNow`, `stopRun`, y los eventos `statusChanged`, `runProgress` y `navigate`.
- **`configureServer({url, altUrl?})`** ([app-android.md §3.4](../../docs/modules/app-android.md#34-url-del-servidor-y-certificados-q107); asignado aquí por la auditoría de coherencia del 2026-11-24, hallazgo I5):
  - valida cada URL: `https`, o `http` solo a *loopback* en compilaciones de depuración; sin credenciales ni fragmento. Si no, `invalid_server_url`;
  - comprueba que `/.well-known/openid-configuration` responde con un documento válido. Si no responde o no es válido, `server_not_reachable`;
  - con un Dispositivo vinculado y un host distinto del guardado, `server_change_requires_unlink` sin mostrar nada;
  - muestra la confirmación nativa con el host; al aceptar guarda las URL en el estado del plugin y la concha recarga la PWA con la CSP nueva (la pantalla `/setup/server` es de 0244).
- **Confirmación nativa** (`AlertDialog`) antes de `configureServer` (host) y `unlink`, y **tras el canje** de `link` con el nombre, el host y la **cuenta dueña** (revisión del PR #16, N11): si se acepta, `confirmLink`; si se rechaza o se cierra, `rejectLink` (revoca el Dispositivo) y el puente responde `link_rejected`. Al cancelar `configureServer` o `unlink`, `cancelled_by_user`.
- **`credential_not_persisted`** (hallazgo M12 de la auditoría): si `link` canjea el código pero el estado del motor es `CredentialNotPersisted` (0229: el Keystore no pudo guardar la credencial), el puente responde con ese código estable sin devolver nada más; el Dispositivo queda sin vincular en el motor y la PWA ofrece repetir la vinculación con un código nuevo.
- `runNow` y `stopRun` usan la mecánica de 0242.
- DTOs del puente sin secretos (comprobado por la prueba de 0224) y códigos de error estables.
- Envoltorio tipado en `src/app/shared/native/device-cloud-backup.ts`; en el navegador responde `notAvailable`.

## Fuera de alcance
- Pantallas que lo usan (0247–0251). Selector de orígenes (0248). Actualización (0251).

## Criterios de aceptación
```gherkin
Escenario: configurar el servidor con confirmación nativa
  Dado la app sin servidor configurado
  Cuando la PWA llama a configureServer con "https://nube.casa.example"
  Entonces el plugin comprueba /.well-known/openid-configuration, muestra un diálogo nativo con "nube.casa.example" y, al aceptar, guarda la URL y recarga la PWA

Escenario: error, el usuario cancela la configuración del servidor
  Dado el diálogo nativo de configureServer
  Cuando el usuario pulsa «Cancelar»
  Entonces el puente responde cancelled_by_user y no se guarda ninguna URL

Escenario: error, URL http en una compilación de producción
  Dado una compilación de producción
  Cuando la PWA llama a configureServer con "http://192.168.1.10:8080"
  Entonces el puente responde invalid_server_url sin mostrar el diálogo

Escenario: error, servidor sin /.well-known
  Dado una URL https cuyo /.well-known/openid-configuration responde 404 o no es alcanzable
  Cuando la PWA llama a configureServer
  Entonces el puente responde server_not_reachable sin mostrar el diálogo ni guardar nada

Escenario: permiso denegado, cambiar de servidor con el Dispositivo vinculado
  Dado el móvil vinculado a "https://nube.casa.example"
  Cuando la PWA llama a configureServer con "https://otra.example"
  Entonces el puente responde server_change_requires_unlink, no muestra el diálogo y no cambia nada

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

Escenario: error, la credencial no se pudo guardar al vincular
  Dado un Keystore que falla al guardar la credencial tras el canje
  Cuando la PWA llama a link con un código válido
  Entonces el puente responde credential_not_persisted, no hay confirmación nativa ni peticiones de Jobs, y el estado queda sin vincular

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
| Unidad (Robolectric) | Cada método con el motor simulado; confirmaciones (aceptar y cancelar); campos extra ignorados; `configureServer` con un servidor HTTP falso (validación de URL, `/.well-known`, Dispositivo vinculado) |
| Unidad (Vitest) | Envoltorio en nativo (simulado) y en el navegador |
| Integración (emulador) | Llamadas reales desde la PWA del APK y diálogos con UI Automator |

## Notas de diseño
- Firmas del puente: decisión local de app-android.md §9.
- `invalid_server_url` y `server_not_reachable` son códigos nuevos del puente (decisión del agente, auditoría de coherencia del 2026-11-24); `network` sigue siendo el error de red del resto de métodos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

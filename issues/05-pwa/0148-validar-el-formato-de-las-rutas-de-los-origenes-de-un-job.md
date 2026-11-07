---
id: 0148
titulo: Validar el formato de las rutas de los orígenes de un Job según la plataforma del Dispositivo
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0010, ADR-0011, ADR-0013]
depende_de: [0109, 0139]
estado: pendiente
---

## Contexto
Decisión del usuario: los orígenes de un Job son rutas del Dispositivo escritas a mano en la PWA, con validación de formato; el agente informa en la siguiente Ejecución si no existen; E6 y E7 podrán añadir un selector. Hasta E4, `ClientPath` era opaco para el servidor. Ver [backup.md §14.3](../../docs/modules/backup.md#143-formato-de-las-rutas-de-los-orígenes).

## Alcance
- Validación de `ClientPath` en `CreateJob` y `UpdateJob` según la plataforma del Dispositivo (`IIdentityQueries.GetDeviceSummaryAsync`) con las reglas de backup.md §14.3; `400 invalid_client_path` con `{source, platform}`.
- Regla del `404` en `targetFolderId` (revisión del PR #12, N4; [backup.md §14.6](../../docs/modules/backup.md#146-targetfolderid-y-la-regla-del-404)): si se deniega `backup.manage` o `write` sobre la carpeta destino y el usuario tampoco tiene `read`, `404 node_not_found` en lugar de `403 node_action_denied`.
- Las mismas reglas como tabla de casos compartida con la validación de la PWA (0169), para que coincidan.
- Código reservado `client_source_not_found` en las constantes del protocolo (`ProtocolErrorCodes`) y la regla de [protocolo-backup.md §6](../../docs/modules/protocolo-backup.md#6-reglas-para-el-agente) para E6 y E7.

## Fuera de alcance
- Comprobar si la ruta existe (lo hace el agente, E6 y E7). Selector de carpetas del Dispositivo (E6, E7). Pantalla (0169).

## Criterios de aceptación
```gherkin
Escenario: rutas válidas por plataforma
  Dado un Dispositivo Windows, uno Linux y uno Android de "lucia"
  Cuando crea Jobs con "C:\Users\lucia\Documentos", "/home/lucia/fotos" y "/storage/emulated/0/DCIM"
  Entonces los tres responden 201

Escenario: error, ruta relativa o con segmentos ".."
  Dado el Dispositivo Linux
  Cuando crea un Job con el origen "fotos" o "/home/lucia/../root"
  Entonces responde 400 invalid_client_path con el nombre del origen y la plataforma, y no se crea nada

Escenario: error, ruta de Windows en un Dispositivo Linux
  Dado el Dispositivo Linux
  Cuando usa "D:\Fotos"
  Entonces responde 400 invalid_client_path

Escenario: URI del selector de Android
  Dado el Dispositivo Android
  Cuando usa "content://com.android.externalstorage.documents/tree/primary%3ADCIM"
  Entonces responde 201

Escenario: permiso denegado a quien no es el propietario
  Dado el superadmin en Sesión Pwa
  Cuando intenta crear un Job en el Dispositivo de "lucia"
  Entonces responde 404 device_not_found, como en 0109, sin validar la ruta

Escenario: permiso denegado, destino sin read
  Dado "lucia" sin ningún permiso sobre "Pablo/Copias"
  Cuando crea un Job con targetFolderId = "Pablo/Copias"
  Entonces responde 404 node_not_found, igual que con un id inexistente; con read y sin write respondería 403 node_action_denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Validador por plataforma (tabla de casos: unidad, UNC, caracteres prohibidos, control, longitud, `.`/`..`, `content://`) |
| Integración | Los escenarios con `POST` y `PUT /api/backup/jobs` |

## Notas de diseño
- Las reglas son decisión local; si E6 o E7 necesitan otras, se cambian en un solo sitio.
- `ClientPath` sigue sin auditarse ni aparecer en eventos ni informes.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

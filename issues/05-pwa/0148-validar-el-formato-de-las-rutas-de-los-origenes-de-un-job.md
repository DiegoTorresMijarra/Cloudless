---
id: 0148
titulo: Validar el formato de las rutas de los orígenes de un Job según la plataforma del Dispositivo
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0010, ADR-0011, ADR-0013, ADR-0031]
depende_de: [0109, 0139]
estado: pendiente
---

## Contexto
Decisión del usuario: los orígenes de un Job son rutas del Dispositivo escritas a mano en la PWA, con validación de formato; el agente informa en la siguiente Ejecución si no existen; E6 y E7 podrán añadir un selector. Hasta E4, `ClientPath` era opaco para el servidor. Ver [backup.md §14.3](../../docs/modules/backup.md#143-formato-de-las-rutas-de-los-orígenes).

> **Cambio de Q100** (decisión del usuario, 2026-11-09, PR #15): las unidades de red quedan fuera del MVP del agente PC, así que el servidor **rechaza las rutas UNC** de Windows al crear o editar un Job con `400 invalid_client_path` y `reason: "network_path_not_supported"`; el resto de errores de formato llevan `reason: "invalid_format"`. Antes se admitían. Se edita este issue (y no se crea otro) porque es la misma regla del mismo validador y de la misma tabla de casos compartida con 0169, el issue sigue sin implementar y no pasa de S. Lo que el servidor no puede detectar (letras de red, montajes de red de Linux) lo sigue omitiendo el agente con `client_source_unsupported` (E6, 0194 y 0197).

## Alcance
- Validación de `ClientPath` en `CreateJob` y `UpdateJob` según la plataforma del Dispositivo (`IIdentityQueries.GetDeviceSummaryAsync`) con las reglas de backup.md §14.3; `400 invalid_client_path` con `{source, platform, reason}`.
- **Cambio de Q100**: en Windows, una ruta que empieza por dos separadores (`\\` o `//`, en cualquier mezcla) y no es del espacio de nombres de Windows (`\\?\`, `\\.\`) es una ruta UNC y se rechaza con `reason: "network_path_not_supported"`, antes de las demás comprobaciones de formato; los demás fallos, `reason: "invalid_format"`. En `UpdateJob` se validan todos los orígenes del cuerpo.
- Regla del `404` en `targetFolderId` (revisión del PR #12, N4; [backup.md §14.6](../../docs/modules/backup.md#146-targetfolderid-y-la-regla-del-404)): si se deniega `backup.manage` o `write` sobre la carpeta destino y el usuario tampoco tiene `read`, `404 node_not_found` en lugar de `403 node_action_denied`.
- Las mismas reglas como tabla de casos compartida con la validación de la PWA (0169), para que coincidan.
- Código reservado `client_source_not_found` en las constantes del protocolo (`ProtocolErrorCodes`) y la regla de [protocolo-backup.md §6](../../docs/modules/protocolo-backup.md#6-reglas-para-el-agente) para E6 y E7.

## Fuera de alcance
- Comprobar si la ruta existe (lo hace el agente, E6 y E7). Detectar letras de unidad de red o montajes de red (el servidor no puede; lo hace el agente, 0194 y 0197). Selector de carpetas del Dispositivo (fuera de E6 por Q104; E7). Pantalla (0169).

## Criterios de aceptación
```gherkin
Escenario: rutas válidas por plataforma
  Dado un Dispositivo Windows, uno Linux y uno Android de "lucia"
  Cuando crea Jobs con "C:\Users\lucia\Documentos", "/home/lucia/fotos" y "/storage/emulated/0/DCIM"
  Entonces los tres responden 201

Escenario: error, ruta relativa o con segmentos ".."
  Dado el Dispositivo Linux
  Cuando crea un Job con el origen "fotos" o "/home/lucia/../root"
  Entonces responde 400 invalid_client_path con el nombre del origen, la plataforma y reason "invalid_format", y no se crea nada

Escenario: error, ruta UNC en un Dispositivo Windows (cambio de Q100)
  Dado el Dispositivo Windows de "lucia"
  Cuando crea un Job con el origen "NAS" = "\\nas\fotos\2024" o "//nas/fotos/2024"
  Entonces responde 400 invalid_client_path con source "NAS", platform "Windows" y reason "network_path_not_supported", y no se crea nada

Escenario: error, editar un Job añadiendo una ruta UNC (cambio de Q100)
  Dado un Job del Dispositivo Windows con el origen "Docs" = "C:\Users\lucia\Documentos"
  Cuando lo edita con If-Match añadiendo el origen "Red" = "\\servidor\recurso"
  Entonces responde 400 invalid_client_path con reason "network_path_not_supported", el Job no cambia y su revision tampoco

Escenario: rutas del espacio de nombres de Windows siguen siendo de formato (cambio de Q100)
  Dado el Dispositivo Windows
  Cuando usa "\\?\C:\Datos" o "\\?\UNC\nas\fotos"
  Entonces responde 400 invalid_client_path con reason "invalid_format"

Escenario: una letra de unidad de red no se puede detectar (cambio de Q100)
  Dado el Dispositivo Windows
  Cuando usa "Z:\Compartido", aunque en el equipo Z: sea una unidad de red
  Entonces responde 201; el agente la omitirá con client_source_unsupported (0197)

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
| Dominio | Validador por plataforma (tabla de casos: unidad, UNC rechazada con `network_path_not_supported` en sus variantes `\\`, `//` y mezcladas, `\\?\` y `\\.\` con `invalid_format`, caracteres prohibidos, control, longitud, `.`/`..`, `content://`; `reason` de cada caso) |
| Integración | Los escenarios con `POST` y `PUT /api/backup/jobs` |

## Notas de diseño
- Las reglas son decisión local; si E6 o E7 necesitan otras, se cambian en un solo sitio.
- `reason` es aditivo en el Problem Details de `invalid_client_path` (Q100); la PWA lo usa para elegir el texto (0169). En Linux y Android no hay reglas nuevas: `//servidor/recurso` es allí una ruta local absoluta válida y los montajes de red solo los ve el agente.
- Un Job que ya tuviera una ruta UNC guardada no se toca: el agente la omite sin borrados y, para editar el Job, hay que cambiar ese origen (backup.md §14.3).
- `ClientPath` sigue sin auditarse ni aparecer en eventos ni informes.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

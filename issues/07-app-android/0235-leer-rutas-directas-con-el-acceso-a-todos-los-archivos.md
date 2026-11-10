---
id: 0235
titulo: Leer orígenes por ruta directa, carpetas o ficheros sueltos, con el acceso a todos los archivos
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0013, ADR-0033]
depende_de: [0227]
estado: pendiente
---

## Contexto
Decisión del usuario: acceso a todos los archivos (`MANAGE_EXTERNAL_STORAGE`) como opción avanzada que el usuario activa en Ajustes; permite rutas directas sin el límite de permisos persistentes de SAF. Ver [app-android.md §4.1 y §4.5](../../docs/modules/app-android.md#45-identidad-de-la-raíz-y-salvaguardas).

## Alcance
- `PathSourceReader`: `accepts` rutas absolutas; `enumerate` con `File` y `Os.lstat` sin seguir enlaces (`client_symlink_skipped`); exclusión fija de `Android/data/app.devicecloud.android/` y `Android/media/app.devicecloud.android/`; directorios ilegibles → subárbol incompleto (`client_unreadable`).
- **Fichero suelto** (decisión del usuario U3, 2026-11-10): una ruta absoluta que es un fichero es un origen cuya raíz es el fichero; la ruta relativa es su nombre.
- **Raíz canonizada** (N8): `File.getCanonicalPath()` de la raíz en cada sonda (`/sdcard/…` → `/storage/emulated/0/…`); los enlaces dentro del origen siguen sin seguirse.
- **API 29** (B3): sin `MANAGE_EXTERNAL_STORAGE` (llega en la API 30), el lector funciona con el modo heredado (`requestLegacyExternalStorage`, `Environment.isExternalStorageLegacy()`) y `READ_EXTERNAL_STORAGE`; sin modo heredado, `AccessLost` y la PWA oculta la opción (0248).
- `confirmMissing` con la **regla B2**: sonda nueva de la raíz (cacheada por lote) con la misma identidad, permiso vigente y carpeta padre (o primer antepasado existente, con la raíz existente) listada sin el nombre; si no, `Unknown`. Para un fichero suelto, la carpeta padre es la del fichero.
- `probe`: sin `Environment.isExternalStorageManager()` (API 30+) o sin el modo heredado y el permiso (API 29) → `AccessLost`; volumen (`StorageManager.getStorageVolume(File)`) ausente o no montado → `NotFound`; ruta inexistente → `NotFound`; identidad (UUID del volumen o `primary`, más `st_ino` de la raíz) distinta → `Changed`. Si 0257 muestra que `st_ino` no es estable sobre FUSE, la identidad usa solo el volumen (ajuste `UseRootInodeIdentity`, **propuesta local, a revisar con S3**).
- `openRead` con `Os.fstat` del descriptor al abrir (N6); el tamaño del plan es el de los bytes leídos.
- Una ruta de otro perfil de usuario de Android (`/storage/emulated/<otro id>`) da `NotFound`.

## Fuera de alcance
- Activar el permiso y elegir la ruta (0248).

## Criterios de aceptación
```gherkin
Escenario: carpeta del almacenamiento interno
  Dado el acceso a todos los archivos concedido y /storage/emulated/0/Documents con 5 ficheros
  Cuando se enumera
  Entonces aparecen las 5 rutas relativas con mtime en milisegundos

Escenario: error, permiso retirado
  Dado el acceso a todos los archivos retirado en Ajustes
  Cuando se sondea
  Entonces devuelve AccessLost

Escenario: tarjeta extraída
  Dado el origen /storage/1A2B-3C4D/Fotos con línea base y la tarjeta virtual expulsada
  Cuando se sondea
  Entonces devuelve NotFound

Escenario: carpeta borrada y recreada
  Dado la línea base tomada con un st_ino de la raíz
  Cuando la carpeta se borra y se vuelve a crear y se sondea
  Entonces devuelve Changed (si UseRootInodeIdentity está activo)

Escenario: permiso denegado en una subcarpeta
  Dado una subcarpeta sin permiso de lectura con ficheros en la línea base
  Cuando se enumera
  Entonces se anota client_unreadable y el subárbol queda incompleto

Escenario: fichero suelto
  Dado el origen /storage/emulated/0/Documents/informe.pdf
  Cuando se sondea y se enumera
  Entonces la raíz es el fichero y la única entrada es "informe.pdf"

Escenario: error, fichero suelto en una tarjeta expulsada al comprobar
  Dado el origen /storage/1A2B-3C4D/a.jpg con línea base y la tarjeta expulsada después de enumerar
  Cuando se llama a confirmMissing
  Entonces la sonda nueva da NotFound y la respuesta es Unknown

Escenario: /sdcard canonizado
  Dado el origen escrito a mano /sdcard/DCIM
  Cuando se sondea
  Entonces la raíz es /storage/emulated/0/DCIM y la identidad se toma de ella

Escenario: API 29 con y sin modo heredado
  Dado un emulador con la API 29
  Cuando el modo heredado está activo y READ_EXTERNAL_STORAGE concedido, o no lo está
  Entonces el origen se lee con File en el primer caso y da AccessLost en el segundo

Escenario: el motor no se copia a sí mismo
  Dado el origen /storage/emulated/0
  Cuando se enumera
  Entonces no aparece nada de Android/data/app.devicecloud.android ni de Android/media/app.devicecloud.android
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `SourceReader` en el emulador con el permiso concedido por `appops` |
| Integración (emulador) | Permiso retirado, tarjeta virtual, carpeta recreada, subcarpeta ilegible, exclusión de las carpetas de la app, ruta de otro perfil (`pm create-user`), fichero suelto, `/sdcard`, tarjeta expulsada entre la enumeración y `confirmMissing`; emulador con la API 29 con y sin modo heredado |

## Notas de diseño
- El permiso se declara en el manifiesto; Android lo concede solo desde Ajustes.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0235
titulo: Leer orígenes por ruta directa con el acceso a todos los archivos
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
- `probe`: sin `Environment.isExternalStorageManager()` → `AccessLost`; volumen (`StorageManager.getStorageVolume(File)`) ausente o no montado → `NotFound`; ruta inexistente → `NotFound`; identidad (UUID del volumen o `primary`, más `st_ino` de la raíz) distinta → `Changed`. Si 0257 muestra que `st_ino` no es estable sobre FUSE, la identidad usa solo el volumen (ajuste `UseRootInodeIdentity`, **propuesta local, a revisar con S3**).
- `confirmMissing` con `Os.lstat`; `openRead` con tamaño y `mtime` al abrir.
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

Escenario: el motor no se copia a sí mismo
  Dado el origen /storage/emulated/0
  Cuando se enumera
  Entonces no aparece nada de Android/data/app.devicecloud.android ni de Android/media/app.devicecloud.android
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `SourceReader` en el emulador con el permiso concedido por `appops` |
| Integración (emulador) | Permiso retirado, tarjeta virtual, carpeta recreada, subcarpeta ilegible, exclusión de las carpetas de la app, ruta de otro perfil (`pm create-user`) |

## Notas de diseño
- El permiso se declara en el manifiesto; Android lo concede solo desde Ajustes.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

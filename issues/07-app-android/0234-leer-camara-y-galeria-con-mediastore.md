---
id: 0234
titulo: Leer el origen «Cámara y galería» con MediaStore, sus volúmenes y su versión
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0013, ADR-0033]
depende_de: [0227]
estado: pendiente
---

## Contexto
Decisión del usuario: «cámara y galería» vía MediaStore como origen especial (`READ_MEDIA_IMAGES`/`READ_MEDIA_VIDEO`); una tarjeta extraída o MediaStore que reindexa nunca propagan borrados. Representación en [app-android.md §4.1 y §4.4](../../docs/modules/app-android.md#41-tipos-y-clientpath) y salvaguardas en [§4.5](../../docs/modules/app-android.md#45-identidad-de-la-raíz-y-salvaguardas).

## Alcance
- `MediaStoreSourceReader`: `accepts` solo `content://media/external/file`; consulta por volumen de `MediaStore.getExternalVolumeNames()` filtrando `MEDIA_TYPE` imagen y vídeo; ruta `interno/<RELATIVE_PATH><DISPLAY_NAME>` (`external_primary`) o `sd-<volumen>/…`; `mtime` de `DATE_MODIFIED` en segundos (o `DATE_ADDED`); `IS_PENDING = 1` se omite.
- `probe` por volumen: permiso de medios ausente → `AccessLost`; acceso **parcial** (API 34+) → enumera lo visible con `AccessState = Partial`; volumen de la línea base ausente → sus entradas fuera de los candidatos; `MediaStore.getVersion(context, volumen)` distinta de la de la línea base → `Changed` para ese volumen.
- `confirmMissing`: nueva consulta por volumen, `RELATIVE_PATH` y `DISPLAY_NAME` (incluidos los pendientes) **y** `File(DATA).exists()`; si alguna dice que existe, no es un borrado. Un elemento en la papelera de la galería cuenta como borrado.
- `openRead` con `openInputStream` de la URI del elemento.

## Fuera de alcance
- Pedir el permiso (0248). Decidir los borrados (0238).

## Criterios de aceptación
```gherkin
Escenario: fotos y vídeos del almacenamiento interno
  Dado 3 fotos en DCIM/Camera y 1 vídeo en Movies con el permiso de medios concedido
  Cuando se enumera el origen content://media/external/file
  Entonces aparecen interno/DCIM/Camera/… e interno/Movies/… con mtime en segundos y ningún audio ni documento

Escenario: tarjeta SD extraída
  Dado una línea base con fotos en interno/ y en sd-1a2b-3c4d/ y la tarjeta virtual expulsada
  Cuando se sondea
  Entonces el volumen 1a2b-3c4d figura como ausente y ninguna de sus entradas es candidata a borrado

Escenario: error, MediaStore rehace su base
  Dado una línea base tomada con la versión V1 del volumen external_primary
  Cuando la versión pasa a V2 (pm clear del proveedor de medios en el emulador) y se sondea
  Entonces el volumen da Changed y no hay borrados en esta Ejecución

Escenario: permiso denegado
  Dado el permiso de medios denegado
  Cuando se sondea
  Entonces devuelve AccessLost

Escenario: acceso parcial a fotos
  Dado Android 14 con solo 2 fotos seleccionadas de 300
  Cuando se sondea y se enumera
  Entonces se enumeran las 2, AccessState es Partial y ninguna de las otras 298 es candidata a borrado

Escenario: fichero aún en el disco aunque MediaStore no lo liste
  Dado un elemento de la línea base que no aparece en la consulta pero cuyo fichero existe
  Cuando se llama a confirmMissing
  Entonces responde que existe
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `SourceReader` en el emulador con medios insertados por la prueba |
| Unidad (Robolectric) | Rutas por volumen, `mtime`, `IS_PENDING`, tipos filtrados |
| Integración (emulador) | Tarjeta virtual, cambio de versión, permiso denegado y parcial (API 34+), `confirmMissing` con el fichero presente |

## Notas de diseño
- Prefijos `interno/` y `sd-<volumen>/` y precisión de segundos: decisión local de app-android.md §4.4.
- El permiso `READ_EXTERNAL_STORAGE` se declara con `maxSdkVersion="32"`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

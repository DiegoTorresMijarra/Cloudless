---
id: 0233
titulo: Leer orígenes SAF (árboles y documentos) con permisos persistentes, solo de proveedores locales, y sondear su raíz
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0013, ADR-0033]
depende_de: [0227]
estado: pendiente
---

## Contexto
ADR-0010 y la decisión del usuario: selector de carpetas SAF con permisos persistentes; un árbol SAF revocado o un almacenamiento extraíble desmontado nunca propaga borrados. Ver [app-android.md §4.1, §4.3 y §4.5](../../docs/modules/app-android.md#4-orígenes).

## Alcance
- `SafSourceReader` en `:devicecloud-backup`: `accepts` para URIs de árbol; `enumerate` con `DocumentsContract.buildChildDocumentsUriUsingTree` (una consulta por carpeta, columnas id, nombre, tipo MIME, tamaño, fecha y *flags*), sin `DocumentFile`; ruta relativa con los nombres unidos con `/`; documentos virtuales → `client_cloud_placeholder_skipped`; sin `COLUMN_LAST_MODIFIED` → `mtime` de época y siempre candidato.
- `probe`: proveedor no local (autoridad distinta de `com.android.externalstorage.documents`) → `Unsupported`; permiso ausente en `persistedUriPermissions` o `SecurityException` → `AccessLost`; volumen del id (`primary:` o `XXXX-XXXX:`) no montado o raíz inexistente → `NotFound`; identidad (autoridad, id de la raíz) distinta de la línea base → `Changed`.
- `confirmMissing` con la **regla B2** (revisión del PR #16): `Missing` solo si una sonda nueva de la raíz (cacheada por lote) da `Ok` con la misma identidad, el permiso persistente sigue y el listado de la carpeta padre (o del primer antepasado que exista, con la raíz existente) no contiene el nombre; un `FileNotFoundException`, un error de E/S o de permiso es `Unknown`.
- **Documento SAF** (decisión del usuario U3, 2026-11-10): `accepts` también la URI de un documento (`…/document/…`); la raíz es el documento; ruta relativa = su `COLUMN_DISPLAY_NAME`; sonda `NotFound`/`AccessLost`/`Unsupported`/`Changed` como el árbol; `confirmMissing` siempre `Unknown` (no se puede listar su carpeta padre): **un Documento SAF nunca produce borrados**.
- Proveedor de descargas (`com.android.providers.downloads.documents`) excluido como no local (N8).
- `size` y `mtime` de las columnas del proveedor, consultadas otra vez para la comprobación tras el hash (N6); `openRead` con `openFileDescriptor` y, en la API 30+, `Os.fstat` del descriptor al abrir; el tamaño del plan es el de los bytes leídos.
- `clientPath` comparado byte a byte, sin normalizar la URI (N7).
- Toma y liberación de permisos persistentes (`takePersistableUriPermission`, `releasePersistableUriPermission`) para el selector (0248).
- Pasa la suite de contrato de `SourceReader` en el emulador (proveedor real) y con Robolectric donde basta.

## Fuera de alcance
- Decidir los borrados (0238). Selector en la PWA (0248).

## Criterios de aceptación
```gherkin
Escenario: árbol del almacenamiento interno
  Dado el permiso persistente sobre "primary:DCIM" con 3 ficheros en dos carpetas
  Cuando se enumera
  Entonces aparecen las 3 rutas relativas con tamaño y mtime en milisegundos, sin leer contenido

Escenario: error, permiso revocado
  Dado el permiso persistente liberado desde Ajustes
  Cuando se sondea el origen
  Entonces devuelve AccessLost y no enumera nada

Escenario: tarjeta SD extraída
  Dado un árbol "1A2B-3C4D:Fotos" y la tarjeta virtual del emulador expulsada
  Cuando se sondea
  Entonces devuelve NotFound

Escenario: permiso denegado a un proveedor en la nube
  Dado un árbol de un proveedor de documentos que no es el almacenamiento local
  Cuando se sondea
  Entonces devuelve Unsupported y no se lee nada

Escenario: fichero que reaparece
  Dado una entrada que falta en la enumeración pero existe al llamar a confirmMissing
  Cuando se comprueba
  Entonces responde Present

Escenario: error, FileNotFoundException con la tarjeta expulsada
  Dado un árbol de la tarjeta SD con línea base y la tarjeta expulsada después de enumerar
  Cuando se llama a confirmMissing de uno de sus ficheros y el proveedor lanza FileNotFoundException
  Entonces la sonda nueva da NotFound y la respuesta es Unknown

Escenario: documento suelto
  Dado el permiso persistente sobre el documento "primary:Documents/informe.pdf"
  Cuando se sondea y se enumera
  Entonces la sonda da Ok y la única entrada es "informe.pdf" con su tamaño y mtime

Escenario: permiso denegado sobre un documento revocado o borrado
  Dado el documento "informe.pdf" en la línea base cuyo permiso se revoca, o que se borra
  Cuando se sondea y se llama a confirmMissing
  Entonces la sonda da AccessLost o NotFound, confirmMissing responde Unknown y nunca hay un borrado

Escenario: documento virtual
  Dado un documento con FLAG_VIRTUAL_DOCUMENT dentro del árbol
  Cuando se enumera
  Entonces se omite con client_cloud_placeholder_skipped
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite de `SourceReader` en el emulador con el proveedor de almacenamiento local |
| Unidad (Robolectric) | Mapeo de columnas, rutas, `mtime` ausente, proveedor no local |
| Integración (emulador) | Permiso revocado, tarjeta virtual expulsada (`sm` en `adb shell`) también entre la enumeración y `confirmMissing`, proveedor de pruebas que simula uno en la nube, documento suelto revocado y borrado |

## Notas de diseño
- Limitación aceptada (app-android.md §4.5): una carpeta SAF borrada y vuelta a crear con el mismo nombre no se detecta como `Changed`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

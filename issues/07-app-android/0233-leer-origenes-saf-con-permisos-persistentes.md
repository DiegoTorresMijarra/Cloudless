---
id: 0233
titulo: Leer orígenes SAF con permisos persistentes, solo de proveedores locales, y sondear su raíz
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
- `confirmMissing`: consulta del documento por su ruta desde la raíz; una excepción de E/S o de permiso cuenta como «no se sabe» (no es un borrado).
- `openRead` con `openInputStream` y comprobación de tamaño y fecha al abrir.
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
  Entonces responde que existe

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
| Integración (emulador) | Permiso revocado, tarjeta virtual expulsada (`sm` en `adb shell`), proveedor de pruebas que simula uno en la nube |

## Notas de diseño
- Limitación aceptada (app-android.md §4.5): una carpeta SAF borrada y vuelta a crear con el mismo nombre no se detecta como `Changed`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

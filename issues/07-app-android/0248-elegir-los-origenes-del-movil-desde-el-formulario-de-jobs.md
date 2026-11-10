---
id: 0248
titulo: Elegir los orígenes del móvil desde el formulario de Jobs y gestionar sus permisos
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0148, 0169, 0233, 0234, 0235, 0246]
estado: pendiente
---

## Contexto
Decisión del usuario: SAF con permisos persistentes, «cámara y galería» por MediaStore y acceso a todos los archivos como opción avanzada en Ajustes; en el Android, este selector cubre el pendiente de Q104. Ver [app-android.md §4.2 y §4.3](../../docs/modules/app-android.md#42-selector).

## Alcance
- Métodos del puente `pickFolder({regrantFor?})`, `pickDocument({regrantFor?})`, `requestMediaAccess`, `getAllFilesAccess` y `openAllFilesAccessSettings`; con el acceso a todos los archivos activo, `pickFolder` y `pickDocument` devuelven la ruta directa equivalente (raíz canonizada, N8) y sueltan el permiso SAF. Un documento del proveedor de descargas o de un proveedor no local → `unsupported_provider` (N8).
- Formulario de Jobs (0169) cuando el Dispositivo es este móvil: «Elegir carpeta…», «Elegir fichero…» (decisión del usuario U3, 2026-11-10), «Cámara y galería» (`content://media/external/file`) y «Ruta (acceso a todos los archivos)» (carpeta o fichero), más la ruta a mano; para otros Dispositivos, sin cambios. En la API 29, la ruta directa solo aparece con el modo heredado activo (B3).
- **«Cámara y galería» con `keep` propuesto** (decisión del usuario U2, 2026-11-10): al añadir el origen, si el Job tiene `propagate`, el formulario propone cambiarlo a `keep` con la explicación de que «Liberar espacio» de Google Fotos o la papelera de la galería borran del móvil lo que sigue en el servidor y, con `propagate`, también lo enviarían a la papelera del servidor; el usuario puede quedarse con `propagate`.
- **Volver a conceder** (N7): `regrantFor` abre el selector con `EXTRA_INITIAL_URI` y solo acepta la **misma URI byte a byte** (`regrant_mismatch` si no); el origen conserva su `clientPath` y su línea base. `clientPath` se guarda sin normalizar.
- Al guardar o pulsar «Ejecutar ahora», `refreshJobs()`.
- En «Este móvil», cada origen con su permiso (`AccessState`) y un botón para volver a concederlo.

## Fuera de alcance
- Validación del formato en el servidor (0148, sin cambios).

## Criterios de aceptación
```gherkin
Escenario: elegir una carpeta con SAF
  Dado el formulario de un Job del Pixel abierto en la app del Pixel
  Cuando el usuario elige "Documentos" en el selector del sistema
  Entonces el origen se guarda con la URI del árbol y el permiso persistente queda tomado

Escenario: cámara y galería propone keep
  Dado el permiso de medios concedido y un Job con deleteMode propagate
  Cuando el usuario pulsa «Cámara y galería»
  Entonces se añade el origen content://media/external/file con el nombre «Cámara y galería», el formulario propone keep y explica la diferencia con propagate («Liberar espacio» y la papelera de la galería)

Escenario: el usuario elige propagate para cámara y galería
  Dado la propuesta de keep al añadir «Cámara y galería»
  Cuando el usuario elige mantener propagate y guarda
  Entonces el Job se guarda con propagate

Escenario: elegir un fichero suelto
  Dado el formulario de un Job de este móvil
  Cuando el usuario pulsa «Elegir fichero…» y elige "informe.pdf" del almacenamiento interno
  Entonces el origen se guarda con la URI del documento byte a byte y el permiso persistente queda tomado

Escenario: error, fichero del proveedor de descargas
  Dado el selector de ficheros abierto
  Cuando el usuario elige un fichero desde la vista «Descargas» del proveedor de descargas
  Entonces el formulario responde unsupported_provider y pide elegirlo desde el almacenamiento interno

Escenario: volver a conceder con la misma URI
  Dado un origen SAF con client_source_access_lost
  Cuando el usuario pulsa «Volver a conceder» y elige otra carpeta distinta
  Entonces el formulario responde regrant_mismatch y el origen no cambia; si elige la misma, el origen vuelve a Ok con su línea base

Escenario: API 29 sin modo heredado
  Dado Android 10 sin el modo heredado activo
  Cuando se abre el formulario de un Job de este móvil
  Entonces la opción «Ruta» no aparece

Escenario: ruta directa con el acceso a todos los archivos
  Dado el acceso a todos los archivos concedido
  Cuando el usuario elige "DCIM" del almacenamiento interno
  Entonces el origen se guarda como /storage/emulated/0/DCIM y no se gasta un permiso SAF

Escenario: permiso denegado de medios
  Dado el usuario deniega el permiso de medios
  Cuando pulsa «Cámara y galería»
  Entonces el formulario explica que hace falta el permiso y no añade el origen

Escenario: error, el usuario cancela el selector
  Dado el selector del sistema abierto
  Cuando el usuario vuelve sin elegir
  Entonces el formulario no cambia

Escenario: formulario de otro Dispositivo
  Dado el formulario del "Portátil" abierto en la app del Pixel
  Cuando se muestra
  Entonces solo ofrece escribir la ruta a mano

Escenario: volver a conceder un permiso perdido
  Dado un origen con client_source_access_lost en el último informe
  Cuando el usuario pulsa «Volver a conceder» en «Este móvil»
  Entonces se abre el selector o el diálogo correspondiente y, al concederlo, el origen vuelve a Ok
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Formulario en nativo y en navegador con el puente simulado, axe |
| Unidad (Robolectric) | Conversión de la URI SAF a ruta directa (carpeta y fichero) con la raíz canonizada, liberación del permiso, rechazo del proveedor de descargas, comparación byte a byte de `regrantFor` |
| Integración (emulador) | Selectores de carpeta y de fichero, «Volver a conceder» con `EXTRA_INITIAL_URI`, permiso de medios y acceso a todos los archivos con UI Automator; emulador con la API 29 |

## Notas de diseño
- Para el PC, Q104 sigue igual (sin selector).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

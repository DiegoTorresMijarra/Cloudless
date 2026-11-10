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
- Métodos del puente `pickFolder`, `requestMediaAccess`, `getAllFilesAccess` y `openAllFilesAccessSettings`; con el acceso a todos los archivos activo, `pickFolder` devuelve la ruta directa equivalente y suelta el permiso SAF.
- Formulario de Jobs (0169) cuando el Dispositivo es este móvil: «Elegir carpeta…», «Cámara y galería» (`content://media/external/file`) y «Ruta (acceso a todos los archivos)», más la ruta a mano; para otros Dispositivos, sin cambios.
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

Escenario: cámara y galería
  Dado el permiso de medios concedido
  Cuando el usuario pulsa «Cámara y galería»
  Entonces se añade el origen content://media/external/file con el nombre «Cámara y galería»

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
| Unidad (Robolectric) | Conversión de la URI SAF a ruta directa, liberación del permiso |
| Integración (emulador) | Selector SAF, permiso de medios y acceso a todos los archivos con UI Automator |

## Notas de diseño
- Para el PC, Q104 sigue igual (sin selector).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

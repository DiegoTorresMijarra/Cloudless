---
id: 0364
titulo: Exportar el árbol legible y las Versiones de forma incremental por hash contra el manifiesto
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0040, ADR-0004]
depende_de: [0355, 0362]
estado: pendiente
---

## Contexto
Núcleo del motor del export en el servidor: [replication.md §9.3](../../docs/modules/replication.md#93-ejecución-de-export-en-el-servidor), pasos 4–6, y [§5.5](../../docs/modules/replication.md#55-escritura-papelera-y-bloqueo).

## Alcance
- Sin purga al empezar: la papelera del disco se purga una sola vez, al confirmar (0365).
- Con un *override* más estrecho que el perfil por defecto, el paso «lo que sobra» solo considera las rutas dentro de las raíces del *override*.
- Copia por orden (Versiones actuales del árbol, después el CAS; por Espacio y ruta): sin cambios → nada; mismo `NodeId` en otra ruta con el mismo hash → renombrar; si no, leer el Blob con `OpenBlobAsync` y escribir. La Versión actual sustituida va al CAS (Versiones «todas») o a la papelera del disco (solo la actual).
- Lo que sobra (borrado o movido en el servidor, fuera de alcance, Versiones purgadas) → papelera del disco con su motivo.
- Un fichero del árbol modificado a mano (otro hash que el manifiesto) se reescribe desde el servidor y la copia del usuario va a la papelera del disco.
- Incidencias (`blob_missing`, `unsafe_path`, `path_too_long`) en `ExportRunIssue` y `Stats`.

## Fuera de alcance
- Metadatos, volcado y confirmación (0365); límites (0367); fallos del disco (0368); verificación (0369).

## Criterios de aceptación
```gherkin
Escenario: incremental
  Dado un export completado de 1000 ficheros
  Cuando se modifican 3 ficheros en el servidor y se exporta otra vez
  Entonces solo se escriben 3 y las 3 Versiones anteriores van a versions/ con Versiones "todas"

Escenario: borrado en el servidor
  Dado un fichero exportado que se envía a la papelera en el servidor
  Cuando se exporta otra vez con Versiones "actual"
  Entonces el fichero se mueve a .devicecloud/trash/ con motivo deleted y se purga a los 30 días

Escenario: override más estrecho
  Dado un Destino con perfil por defecto "Fotos" y "Documentos" ya exportados
  Cuando se lanza una Ejecución con override solo de "Fotos/2026"
  Entonces solo se escribe "Fotos/2026", nada de "Documentos" ni del resto de "Fotos" va a la papelera del disco y el volcado anterior no cambia

Escenario: renombrado en el servidor
  Cuando se renombra una carpeta con 500 ficheros en el servidor
  Entonces el export la renombra en el disco sin volver a copiar los ficheros

Escenario: error, Blob que falta
  Dado un Blob del inventario que ya no está en el motor
  Cuando se copia
  Entonces se registra blob_missing y la Ejecución sigue y acaba CompletedWithErrors

Escenario: permiso denegado, ruta que escapa
  Dada una carpeta del árbol del disco sustituida por un enlace
  Cuando el export escribe debajo
  Entonces registra unsafe_path y no escribe fuera de DeviceCloud-Export
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Planificación con el adaptador en memoria (tabla de casos: nuevo, igual, cambiado, movido, borrado, fuera de alcance, manipulado) |
| Integración | Export real a un directorio temporal con PostgreSQL y el `FileSystemBlobStore` |

## Notas de diseño
- El renombrado por `NodeId` es una optimización (decisión del agente); si falla, se copia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

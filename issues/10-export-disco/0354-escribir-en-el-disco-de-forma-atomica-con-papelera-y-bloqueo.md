---
id: 0354
titulo: Escribir en el disco de forma atómica, con papelera del disco, purga y bloqueo con latido
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0040]
depende_de: [0353]
estado: pendiente
---

## Contexto
Decisión del usuario: lo borrado en el servidor y las Versiones purgadas van a `.devicecloud/trash/` y se purgan a los 30 días, configurable por disco. Ver [replication.md §5.5](../../docs/modules/replication.md#55-escritura-papelera-y-bloqueo).

## Alcance
- Sesión de disco de la biblioteca (`LocalDiskSession`) sobre `IExportFileSystem`: temporal en `.devicecloud/tmp/` con `O_EXCL|O_NOFOLLOW`, SHA-256 al escribir y comparación con el esperado, `fsync`, `mtime` = `SourceMTime`, renombrado dentro del manejador de carpeta y registro en el manifiesto por lotes (100 ficheros o 30 s).
- Recorrido de rutas por segmentos sin seguir enlaces; `unsafe_path` si un segmento es un enlace o un fichero.
- Movimiento al CAS o a la papelera del disco (sin copia), renombrado de movidos en el servidor por `NodeId`, purga de la papelera pasados `DiskTrashDays` respetando **siempre** `dump_blobs`, en un único momento (al final de una Ejecución confirmada, después de reescribir `dump_blobs`); con `DiskTrashDays = 0`, en ese mismo momento y también respetando `dump_blobs`, nunca «en el acto».
- Bloqueo `.devicecloud/lock` con `O_EXCL`, latido cada 60 s y toma de uno caducado (10 min); vaciado de `tmp/` al abrir.
- Rehash de ficheros que existen en el disco sin fila en el manifiesto (corte entre renombrar y registrar).

## Fuera de alcance
- Qué se copia (planificación del motor, 0364 y 0381).

## Criterios de aceptación
```gherkin
Escenario: corte entre renombrar y registrar
  Dado un fichero ya renombrado en el árbol sin fila en el manifiesto
  Cuando la siguiente sesión lo encuentra con el hash esperado
  Entonces lo registra sin volver a escribirlo

Escenario: papelera con volcado protegido
  Dados en la papelera del disco un fichero de hace 45 días cuyo hash está en dump_blobs y otro de hace 45 días que no
  Cuando se purga con DiskTrashDays = 30
  Entonces solo se borra el segundo

Escenario: papelera a cero días con volcado
  Dado DiskTrashDays = 0 y un fichero movido a la papelera cuyo hash está en dump_blobs
  Cuando termina la Ejecución confirmada
  Entonces ese fichero sigue en la papelera y el resto se purga

Escenario: dos sesiones sobre el mismo disco
  Dado un bloqueo con latido de hace 2 minutos
  Cuando otra sesión intenta abrir
  Entonces recibe Locked; con un latido de hace 15 minutos, lo toma

Escenario: permiso denegado, enlace en la ruta
  Dada una carpeta del árbol sustituida por un enlace simbólico a /etc
  Cuando se escribe un fichero debajo
  Entonces no se escribe nada fuera de DeviceCloud-Export y se registra unsafe_path

Escenario: error, hash distinto al escribir
  Cuando el contenido recibido no tiene el SHA-256 esperado
  Entonces se borra el temporal y el elemento falla con hash_mismatch
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Sesión con un `IExportFileSystem` falso que falla en cada paso (inyección de fallos) |
| Integración | Sobre un directorio temporal real en Linux: enlaces, bloqueo, purga |

## Notas de diseño
- Lotes y latido: **propuestas locales**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

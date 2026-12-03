---
id: 0416
titulo: Subir el inventario de un vínculo al CAS cifrado de forma incremental, con arrendamiento y sin LIST
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0040, ADR-0044, ADR-0043, ADR-0004]
depende_de: [0362, 0367, 0407, 0414]
estado: pendiente
---

## Contexto
El motor de E10 sirve para todos los adaptadores (ADR-0040); el S3 guarda el estado de réplica en el servidor y compara sin listar el proveedor (ADR-0044). Pasos 1–4 de [replication-s3.md §10](../../docs/modules/replication-s3.md#10-ejecución-de-réplica).

## Alcance
- `ReplicaWorker` en `DeviceCloud.Jobs` (`MaxConcurrentReplicaRuns` = 1) que toma Ejecuciones `Replicate` en `Preparing`.
- Sesión: arrendamiento con latido (60 s), secretos (`Missing`/`Unreadable` → `Failed(secrets_unreadable)`; el Destino y el aviso los hace 0422), marcador (identificador de registro distinto → `remote_taken_over` y Destino deshabilitado; `remote_format_unsupported`). Solo Destinos `ReadWrite`.
- Lectura de Blobs con el `IExportThrottle` de la instancia de E10 (0367).
- Inventario con la raíz del vínculo y su modo (0362), sin filtro de permisos.
- Subida por orden (actuales, anteriores): `Live` → nada; `Trashed` → revivir sin subir; si no, leer con `IExportThrottle`, calcular el SHA-256 mientras se cifra, subir (`blob_hash_mismatch` aborta esa subida) y registrar `Live` por lotes (100 o 30 s).
- Deduplicación entre vínculos del mismo Destino por `ReplicaObject`.
- Recuentos de la Ejecución (objetos y bytes subidos, revividos, peticiones por tipo).

## Fuera de alcance
- Metadatos y confirmación (0417), papelera (0418), volcado (0419), retenciones (0420), disparos (0421), fallos (0422).

## Criterios de aceptación
```gherkin
Escenario: primera Ejecución
  Dado un vínculo de una carpeta con 1000 ficheros
  Cuando se ejecuta
  Entonces se suben 1000 objetos cifrados y ReplicaObject tiene 1000 filas Live

Escenario: segunda Ejecución sin cambios
  Cuando se vuelve a ejecutar sin cambios en el servidor
  Entonces no se sube ningún Blob y no se hace ningún LIST de b/

Escenario: deduplicación entre vínculos
  Dado dos vínculos del mismo Destino con el mismo fichero
  Cuando se ejecutan los dos
  Entonces el Blob se sube una sola vez

Escenario: Blob revivido
  Dado un Blob Trashed en el Destino que vuelve a estar en el inventario
  Cuando se ejecuta
  Entonces pasa a Live sin subirlo

Escenario: dos Ejecuciones a la vez
  Dado una Ejecución activa del Destino
  Cuando otra intenta abrir sesión
  Entonces no obtiene el arrendamiento y no escribe nada

Escenario: réplica tomada por otro servidor
  Dado un marcador remoto con otro registrationId
  Cuando se abre la sesión
  Entonces Failed(remote_taken_over) y el Destino pasa a Disabled(remote_taken_over)

Escenario: caída a mitad
  Dado una Ejecución cortada tras subir 600 objetos
  Cuando se ejecuta de nuevo
  Entonces no vuelve a subir esos 600
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Motor con PostgreSQL y el motor S3 local; recuento de peticiones |

## Notas de diseño
- El motor no llama a métodos de árbol legible en un adaptador sin `ReadableTree`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

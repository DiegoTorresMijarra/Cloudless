---
id: 0401
titulo: Ampliar el puerto de Destinos con el lector de réplica y la suite de contrato para Destinos remotos
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0040, ADR-0044, ADR-0017]
depende_de: [0351, 0399]
estado: pendiente
---

## Contexto
ADR-0044 (punto 4) añade al puerto de ADR-0040, de forma aditiva, `IReplicaReader` (capacidad `Readback`) para la reconciliación, la restauración y la reconstrucción. El S3 no tiene árbol legible. Ver [replication-s3.md §5](../../docs/modules/replication-s3.md#5-puertos).

## Alcance
- `IReplicaReader` e `IReplicaReaderFactory` en `Replication.Application`; capacidad `Readback` en `TargetCapabilities`. El lector lista por área con `startAfter` y, con versionado, lista las **versiones** de un objeto y lee una versión concreta (U2 de la revisión del PR #23), para recuperar la última que descifra.
- Adaptador **en memoria** de referencia con `ContentAddressedVersions`, `DbDump`, `Trash`, `Encryption` y `Readback` y **sin** `ReadableTree`, que guarda su estado de réplica fuera del medio (como el S3).
- `ReplicationTargetContract` ampliada: un adaptador sin `ReadableTree` lanza `NotSupportedException` en `PutTreeFileAsync`/`MoveTreeFileAsync`; `Readback` devuelve lo escrito; sesión exclusiva por arrendamiento; reapertura tras una caída a mitad de un `PutBlobAsync` (no queda nada visible); purga con hashes protegidos; listado del CAS remoto.
- La suite se parametriza por capacidades: cada adaptador ejecuta solo los casos de lo que declara.

## Fuera de alcance
- Adaptador S3 (0407) y su ejecución de la suite (0411).

## Criterios de aceptación
```gherkin
Escenario: adaptador sin árbol legible
  Dado el adaptador en memoria remoto
  Cuando el motor llama a PutTreeFileAsync
  Entonces lanza NotSupportedException y la suite lo comprueba

Escenario: lectura de lo escrito
  Dado un Blob escrito y confirmado en una sesión
  Cuando se abre un lector y se lee ese Blob
  Entonces el contenido es el escrito

Escenario: escritura interrumpida
  Dado un PutBlobAsync cancelado a mitad
  Cuando se lista el CAS con el lector
  Entonces ese Blob no aparece

Escenario: versión anterior legible
  Dado un adaptador con versionado y un objeto cuya versión actual está corrupta
  Cuando se listan sus versiones y se lee la anterior por su identificador
  Entonces el contenido es el que se escribió antes

Escenario: LocalDisk sigue en verde
  Cuando se ejecuta la suite ampliada con el adaptador LocalDisk de E10
  Entonces pasa con sus capacidades (sin Readback)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite ampliada con el adaptador en memoria remoto y con `LocalDisk` |

## Notas de diseño
- `IReplicaSession` no cambia (ADR-0040).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

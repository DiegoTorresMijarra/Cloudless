---
id: 0105
titulo: Modelar las subidas y el staging local con su suite de contrato
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0012, ADR-0017]
depende_de: [0001]
estado: pendiente
---

## Contexto
Primer issue del módulo Ingest: el dominio de la subida y el puerto de staging con su adaptador de disco local. ADR-0017 exige una suite de contrato por cada adaptador de un puerto; el staging es el primero de E4. El proyecto `tests/Contracts` lo crea el spike 0001. Ver [ingest.md §2](../../docs/modules/ingest.md#22-estados-de-una-subida), [§3.1](../../docs/modules/ingest.md#31-puertos-de-salida-en-devicecloudingestapplication) y [§10](../../docs/modules/ingest.md#10-estrategia-de-tests-adr-0017).

## Alcance
- Agregado `Upload` en `Ingest.Domain` con la máquina de estados de ingest.md §2.2 (`Waiting` … `Cancelled`, `CancelRequested`, *lease* de finalización con `FinalizeToken`), la comprobación de propiedad (la subida es de un Dispositivo) y la comparación de los metadatos tus con la concesión (`runId`, `nodePath` comparado de forma ordinal exacta con la ruta del manifiesto, `sha256`, `size`, `mtime`, `Upload-Length`).
- Generación de `UploadId`, `TusResourceId` y `StagingKey` aleatorios de 128 bits (base64url).
- Puerto `IUploadStagingStore` y adaptador de **disco local** en `Ingest.Infrastructure` (directorio configurable, `fsync` antes de volver de `AppendAsync`, lo escrito se conserva si se cancela a mitad, espacio libre del volumen).
- Fake en memoria del puerto para los tests de aplicación.
- Volumen propio para `Ingest:Staging:RootPath` en `deploy/docker-compose.yml` si el servidor ya está en el compose (0012); si no, se anota para 0012.
- **Suite de contrato** `UploadStagingStoreContract` en `tests/Contracts`, heredada por el adaptador de disco y por el fake.

## Fuera de alcance
- Persistencia de las subidas y fachadas (0107). Endpoint tus (0115).

## Criterios de aceptación
```gherkin
Escenario: escribir por trozos y reanudar
  Dado un staging creado para la clave K
  Cuando se escriben 10 MiB desde el offset 0 y otros 5 MiB desde el offset 10 MiB
  Entonces la longitud es 15 MiB y la lectura devuelve los 15 MiB en orden

Escenario: error, offset que no coincide
  Dado un staging de 10 MiB
  Cuando se escribe desde el offset 8 MiB
  Entonces falla con StagingOffsetMismatchException y la longitud sigue en 10 MiB

Escenario: corte a mitad de escritura
  Dado una escritura de 20 MiB que se cancela tras recibir 7 MiB
  Cuando se consulta la longitud
  Entonces es 7 MiB y esos bytes se leen íntegros

Escenario: borrado idempotente
  Dado un staging borrado
  Cuando se vuelve a borrar
  Entonces no falla

Escenario: metadatos que no coinciden con la concesión
  Dado una concesión con sha256 H y size 100
  Cuando el dominio compara unos metadatos tus con size 101
  Entonces devuelve MetadataMismatch(size)

Escenario: transición inválida
  Dado una subida Waiting
  Cuando se intenta crear su recurso tus
  Entonces el dominio devuelve NotReady

Escenario: permiso denegado, subida de otro Dispositivo
  Dado una subida del Dispositivo D1
  Cuando el dominio comprueba la propiedad con el Dispositivo D2
  Entonces devuelve NotFound (no NotOwned), para no revelar que existe
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Máquina de estados (propiedad: desde un estado terminal no se sale; una subida con `CancelRequested` nunca llega a `Committed` salvo que el registro final ya estuviera en curso, ingest.md §6.5 I3), comparación de metadatos (tabla de casos) |
| Contrato | `UploadStagingStoreContract` contra el adaptador de disco (directorio temporal) y el fake |

## Notas de diseño
- El staging en S3 multipart queda fuera de E4; si el spike S3 lo aconseja, será otro adaptador que pase la misma suite.
- Ningún dato del cliente entra en la ruta del fichero de staging (`StagingKey` aleatoria).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

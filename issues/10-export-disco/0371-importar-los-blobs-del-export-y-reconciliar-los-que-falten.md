---
id: 0371
titulo: Importar los Blobs del export y reconciliar los que falten tras restaurar
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0004, ADR-0005]
depende_de: [0370]
estado: pendiente
---

## Contexto
El volcado referencia Blobs que están en el árbol, en el CAS o en la papelera del disco; con perfil «solo la actual», las Versiones anteriores no viajan. Ver [replication.md §8.1](../../docs/modules/replication.md#81-comando), pasos 4–5, y [storage.md §16.3](../../docs/modules/storage.md#163-reconstrucción).

## Alcance
- `IStorageDisasterRecovery` en `Storage.Contracts` (solo la usa el comando): `ListPresentBlobsAsync`, `ImportBlobAsync` (comprueba el hash) y `ReconcileMissingBlobsAsync`.
- Búsqueda del contenido por hash con el manifiesto (árbol, `versions/`, papelera) leyendo por manejadores sin seguir enlaces y validando las rutas del manifiesto como relativas y seguras; 4 en paralelo; reanudable con `ExistsAsync` y con el progreso del comando (0370): los pasos 4 y 5 se marcan terminados en `RestoreProgress`. Los `missingBlobs` de `dump-info.json` cuentan como faltantes sin buscarlos.
- Reconciliación: Versiones sin Blob borradas (la actual pasa a la de clave mayor restante; un `File` sin Versiones se purga), miniaturas sin Blob reencoladas, Blobs sin contenido fuera del índice, contadores recalculados; informe `restore-report.json`.

## Fuera de alcance
- Reinicio de credenciales (0372).

## Criterios de aceptación
```gherkin
Escenario: todos los Blobs
  Dado un export con Versiones "todas" y volcado
  Cuando se restaura
  Entonces cada Blob Present del índice está en el motor con su hash comprobado

Escenario: export solo de la Versión actual con volcado
  Dado un fichero con 3 Versiones de las que solo la actual está en el disco
  Cuando se restaura
  Entonces el fichero queda con una Versión y el informe dice 2 Versiones descartadas

Escenario: Blob en la papelera del disco
  Dado un Blob que el volcado referencia y que solo está en .devicecloud/trash/
  Cuando se restaura
  Entonces se encuentra y se importa

Escenario: error, contenido alterado
  Dado un fichero del árbol modificado a mano
  Cuando se importa su Blob
  Entonces se rechaza por hash, se busca en otra ubicación y, si no hay, cuenta como faltante

Escenario: permiso denegado, ruta del manifiesto manipulada
  Dada una fila del manifiesto con la ruta "../../etc/passwd"
  Cuando se busca el contenido
  Entonces se ignora esa ruta y se registra como insegura
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Import con PostgreSQL y el `FileSystemBlobStore`; reconciliación con faltantes; reanudación tras un corte |
| Dominio | Propiedad: tras reconciliar, toda Versión referencia un Blob `Present` |

## Notas de diseño
- Sin eventos `FileVersionPurged` en la reconciliación (decisión del agente, storage.md §16.3).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

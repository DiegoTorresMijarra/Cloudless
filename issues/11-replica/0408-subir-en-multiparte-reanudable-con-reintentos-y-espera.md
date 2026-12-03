---
id: 0408
titulo: Subir en multiparte de forma reanudable, con reintentos y espera ante los límites del proveedor
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0043, ADR-0015]
depende_de: [0407]
estado: pendiente
---

## Contexto
ADR-0015 avisa de las cuotas y límites de API de cada proveedor. Detalle en [replication-s3.md §14](../../docs/modules/replication-s3.md#14-fallos-reintentos-reanudación-y-costes).

## Alcance
- Multiparte para objetos de más de `MultipartThreshold` (64 MiB): partes de `ChunksPerPart` trozos cifrados (16; más si superaría 10 000 partes), la primera con la cabecera; hasta `MaxConcurrentParts` (4) en paralelo; ETag comprobado por parte.
- Reanudación: `ReplicaMultipartUpload` guarda `UploadId`, sal, partes hechas y tamaño. **Solo se reanudan objetos de tipo `blob`**, y siempre con la **misma sal** (invariante con test: reanudar con otra sal es un error de programación); el volcado, los segmentos y las instantáneas cortados se **abortan** y se suben de nuevo. Al reanudar: `ListParts`, **relectura del Blob entero** para comprobar su SHA-256, cifrado de nuevo desde el trozo de la primera parte pendiente, `CompleteMultipartUpload`. Una subida que ya no hace falta se aborta.
- Al abrir la sesión, listado de las subidas multiparte del prefijo y aborto de las que no están en la tabla y tienen más de 24 h.
- Política de reintentos propia: 429, 500, 502, 503, 504, `SlowDown`, `RequestTimeout`, conexión cortada y tiempo agotado; espera exponencial desde 1 s con *jitter* completo hasta `BackoffMax` (5 min); `Retry-After` hasta `RetryAfterMax` (15 min); `MaxAttemptsPerRequest` (8). La espera acumulada de la Ejecución se informa a la Ejecución (`throttledSeconds`) para que 0422 decida cortar.
- Sin reintentos en 400, 403 y 404 salvo los de la lista.

## Fuera de alcance
- Qué hace la Ejecución al cortar (0422).

## Criterios de aceptación
```gherkin
Escenario: objeto grande
  Dado un Blob de 2 GiB
  Cuando se sube
  Entonces va en partes, el objeto descifrado coincide y no quedan subidas multiparte abiertas

Escenario: reanudación
  Dado una subida de 2 GiB cortada tras 40 partes
  Cuando la siguiente Ejecución la reanuda
  Entonces solo sube las partes que faltaban y el contenido descifrado coincide

Escenario: volcado cortado
  Dado la subida multiparte del volcado cortada a mitad
  Cuando la siguiente Ejecución abre sesión
  Entonces esa subida se aborta y el volcado se sube entero de nuevo

Escenario: Blob cambiado entre intentos
  Dado una subida de un Blob cortada y el Blob leído de nuevo con otro SHA-256
  Cuando se intenta reanudar
  Entonces se aborta con blob_hash_mismatch y no se completa

Escenario: subida huérfana
  Dado una subida multiparte del prefijo de hace 30 horas que no está en la tabla
  Cuando se abre la sesión
  Entonces se aborta

Escenario: 503 con Retry-After
  Dado un proveedor que responde 503 con Retry-After: 7 dos veces y después 200
  Cuando se sube una parte
  Entonces se espera al menos 7 s cada vez y la parte termina bien

Escenario: 403 no se reintenta
  Dado un proveedor que responde 403 AccessDenied
  Cuando se sube un objeto
  Entonces no hay reintentos y el resultado es credentials_rejected

Escenario: intentos agotados
  Dado un proveedor que responde 500 siempre
  Cuando se sube un objeto
  Entonces se hacen 8 intentos y el resultado es provider_unavailable
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios | Cálculo de partes, política de reintentos con reloj falso |
| Integración | Manejador HTTP de prueba que inyecta 429/503 y cortes; reanudación contra el motor local |

## Notas de diseño
- Sin bibliotecas de resiliencia nuevas: bucle propio **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0001
titulo: Crear la suite de contrato de IBlobStore y el harness de comparación SeaweedFS/RustFS
epica: Spikes previos (S1 Motor S3)
tipo: spike
tamaño: M
adrs: [ADR-0005, ADR-0004, ADR-0017]
depende_de: []
estado: pendiente
---

## Contexto
ADR-0005 deja la elección entre SeaweedFS y RustFS para un spike con la suite de contrato del puerto `IBlobStore`. Este issue construye las herramientas; el issue 0002 las ejecuta y decide. Se ejecuta íntegramente en la nube (Docker disponible, imágenes ya descargadas).

## Alcance
- Definir el puerto `IBlobStore` de ADR-0005 (y `BlobHash`, `ByteRange`) en `DeviceCloud.Storage.Application`. Es la única parte de "código de negocio" admitida: es el contrato que el spike necesita, sin lógica.
- Suite de contrato abstracta (`IBlobStoreContractTests`) en `tests/Contracts/`, convertida a proyecto xUnit en este issue: existe/no existe, put + lectura íntegra, lectura por rango, put idempotente del mismo hash, borrado de un Blob inexistente, listado completo con `ListAsync` (`IAsyncEnumerable<BlobHash>` sin paginación en el puerto, tal como lo define ADR-0005; si el motor pagina, el adaptador recorre las páginas internamente), Blob de 0 bytes, Blob de varios GB en streaming.
- Adaptador `DeviceCloud.Adapters.BlobStore.FileSystem` mínimo (referencia que pasa la suite) y primer esqueleto de `BlobStore.S3` con perfiles `seaweedfs` y `rustfs` (path-style, endpoint y credenciales por configuración).
- Fixtures de Testcontainers para ambos motores (imágenes de `deploy/docker-compose.yml`).
- Harness de medida (proyecto de consola en `spikes/s1-blobstore/`): RAM/CPU en reposo y bajo carga (`docker stats`), throughput de ficheros grandes y de muchos pequeños, prueba de integridad tras corte de energía simulado (`docker kill -s KILL` durante escritura y revisión posterior), tiempo de arranque.

## Fuera de alcance
- Ejecutar la comparación y decidir (issue 0002).
- Cifrado en reposo y SSE (se evalúa en 0002 solo como dato).
- Adaptador S3 de producción: reintentos, multipart tuning y observabilidad llegan en E2.

## Criterios de aceptación
```gherkin
Escenario: la suite de contrato pasa con el adaptador de referencia
  Dado el adaptador FileSystem de IBlobStore
  Cuando se ejecuta la suite de contrato
  Entonces todas las pruebas pasan

Escenario: la suite es ejecutable contra cada motor S3
  Dado un contenedor SeaweedFS (perfil seaweedfs) o RustFS (perfil rustfs) arrancado con Testcontainers
  Cuando se ejecuta la suite de contrato con el adaptador S3 apuntando a ese motor
  Entonces el resultado se informa por motor, con las pruebas que fallan identificadas

Escenario: el harness mide y deja resultados reproducibles
  Dado el harness y un motor arrancado
  Cuando se ejecuta con los parámetros por defecto
  Entonces genera un JSON con RAM, CPU, throughput e integridad, y la versión exacta de la imagen usada

Escenario: spike fallido o inconcluyente (motor no arranca o la suite no se puede ejecutar)
  Dado que un motor no arranca o la suite no es ejecutable contra él
  Cuando se detecta en el harness
  Entonces el harness termina con un error explícito, el motor queda marcado "no evaluado" con la causa, y el issue 0002 recibe el dato en lugar de un falso resultado

Escenario: listado completo sin paginación en el puerto
  Dado un motor con más Blobs que el tamaño de página nativo del motor (p. ej. 1.500 en S3)
  Cuando se enumera ListAsync hasta el final
  Entonces se obtienen todos los hashes exactamente una vez, en todos los adaptadores

Escenario: Blob que no existe
  Dado un hash válido no presente en el motor
  Cuando se llama a OpenReadAsync
  Entonces todos los adaptadores producen el mismo y único resultado de "no encontrado" que fije la respuesta a la pregunta abierta P1 de este issue, y la suite lo comprueba con una sola aserción compartida
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suite abstracta de `IBlobStore` heredada por FileSystem, S3/SeaweedFS y S3/RustFS |
| Integración | Fixtures Testcontainers de ambos motores |
| Arquitectura | `BlobStore.S3` y `BlobStore.FileSystem` solo referencian Application/Domain de Storage |

## Notas de diseño
- Puerto en `DeviceCloud.Storage.Application`; firma exacta de ADR-0005. Clave física `blobs/{hash[0..2]}/{hash[2..4]}/{hash}` (arquitectura §3).
- El proyecto de contrato vive en `tests/Contracts/` (hoy solo README) y se añade a `DeviceCloud.slnx`.
- Decisión local: el harness no forma parte de la CI.
- **Pregunta P1 (contrato de "Blob no encontrado")**: ADR-0005 no define qué hace `OpenReadAsync` con un hash inexistente (ni si `DeleteAsync` de un Blob inexistente es idempotente). Propuesta por defecto: `OpenReadAsync` lanza una única excepción del puerto, `BlobNotFoundException` (en `DeviceCloud.Storage.Application`), y `DeleteAsync` es idempotente (no falla). Debe responderla el usuario antes de cerrar este issue; si la respuesta cambia el puerto, se registra en un ADR nuevo que complemente a ADR-0005 (no se edita ADR-0005).
- **Pregunta P2 (paginación)**: la firma de ADR-0005 no pagina `ListAsync`. Este issue la respeta tal cual; si el spike muestra que hace falta reanudar un listado (p. ej. para el GC con millones de Blobs), se plantea como pregunta en `04-handoff-especificador.md`.
- **Estado de P1 y P2** (decisión del usuario en [Q46](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta con condición): E2 trabaja con la propuesta por defecto de P1 y con P2 tal cual (`ListAsync` sin paginación) hasta que S1 concluya. Si S1 cambia el puerto, se registra en un ADR nuevo que complemente a ADR-0005 y se ajustan 0046, 0057 y 0063.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

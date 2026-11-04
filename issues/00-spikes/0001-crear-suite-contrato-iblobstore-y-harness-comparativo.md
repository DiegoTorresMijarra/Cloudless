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
- Suite de contrato abstracta (`IBlobStoreContractTests`) en `tests/Contracts/`, convertida a proyecto xUnit en este issue: existe/no existe, put + lectura íntegra, lectura por rango, put idempotente del mismo hash, borrado de un Blob inexistente, listado con paginación, Blob de 0 bytes, Blob de varios GB en streaming.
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

Escenario: Blob que no existe o hash inválido
  Dado un hash no presente en el motor
  Cuando se llama a OpenReadAsync
  Entonces se lanza BlobNotFoundException (o se devuelve el error definido en el contrato) de forma idéntica en todos los adaptadores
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

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

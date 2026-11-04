# ADR-0004: Versionado en el dominio sobre almacenamiento direccionado por contenido

- Estado: Propuesto
- Fecha: 2026-11-04

## Contexto y problema
Se requiere versionado de objetos, retención configurable, papelera, backup incremental por hash y réplica a nubes (Drive, OneDrive) que no tienen versionado compatible con S3. Los motores S3 autoalojados disponibles tienen un soporte de versionado desigual: Garage no lo tiene y en RustFS es reciente y con bugs recientes en el lifecycle de nodo único.

## Opciones consideradas
- **A.** Delegar en el versionado nativo del motor S3 (`versionId` + reglas de lifecycle).
- **B. Versionado en el dominio con CAS**: blobs inmutables con clave = SHA-256; versiones como metadatos en PostgreSQL.
- **C.** B con el versionado del motor activado además, como red de seguridad.

## Decisión
**Opción B.**
- El contenido se guarda una vez por hash: `blobs/{hh}/{hh}/{sha256}`.
- `Node → FileVersion → Blob(hash)` en PostgreSQL. La versión actual es la última no borrada.
- Retención por espacio (máximo de versiones y/o días), papelera con caducidad y **GC de blobs** con conteo de referencias y periodo de gracia.
- El "bucket" para el usuario es un **Espacio lógico** (raíz del árbol), no un bucket físico.

## Consecuencias
- Positivas:
  - Deduplicación entre dispositivos y usuarios.
  - Incremental trivial: preguntar por un hash es una consulta a BD.
  - El motor solo necesita PUT/GET/HEAD/DELETE/multipart, de modo que es intercambiable (incluido Garage o el sistema de ficheros).
  - Las versiones viajan igual a cualquier destino de réplica o export.
- Negativas:
  - Implementar y probar retención, papelera y GC (riesgo de perder datos si el GC es incorrecto: se exige test de propiedades y periodo de gracia).
  - El bucket físico no es navegable con nombres legibles. Para la lectura humana existe el export legible a disco ([ADR-0019](0019-export-disco-externo.md)).
  - La BD pasa a ser crítica: sin ella, los blobs no tienen nombre. Se exige backup de la BD incluido en el export DR.

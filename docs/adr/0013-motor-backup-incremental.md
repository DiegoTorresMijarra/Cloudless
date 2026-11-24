# ADR-0013: Motor de backup incremental a nivel de archivo

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Contexto y problema
No hay que subir ficheros ya subidos salvo que cambie su hash. Hashear todo en cada pasada es caro en el móvil.

## Opciones consideradas
- **Nivel de archivo**: prefiltro por tamaño y mtime, luego hash.
- Chunks con deduplicación (estilo restic).

## Decisión
Nivel de archivo, con el flujo de [arquitectura §5.1](../research/03-arquitectura-propuesta.md#51-backup-incremental-dispositivo--servidor):
1. Prefiltro `(tamaño, mtime)` contra el índice local.
2. SHA-256 en streaming de los candidatos.
3. Manifiesto por lotes; el servidor responde `unchanged` / `link` / `upload`.
4. tus para `upload`.
5. Borrados según `DeleteMode` del job (`keep` | `propagate` a la papelera).

Para que el chunking pueda añadirse sin romper nada, `BlobHash` y el protocolo de manifiesto se versionan.

## Consecuencias
- Positivas: simple y fiable; `link` evita transferencias por deduplicación entre dispositivos.
- Negativas: un cambio pequeño en un fichero grande lo resube entero (aceptado).

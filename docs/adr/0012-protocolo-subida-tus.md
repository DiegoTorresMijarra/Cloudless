# ADR-0012: Subidas resumibles con tus

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24; complementado por [ADR-0047](0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md))
- Fecha: 2026-11-04

## Contexto y problema
Las subidas desde el móvil sufren cortes de red; un `PUT` único de ficheros grandes falla a menudo. El cliente no debe hablar directamente con el motor S3 (autorización centralizada y motor oculto).

## Opciones consideradas
- **tus** (`tusdotnet` en el servidor; clientes Android/JS/.NET).
- URLs presignadas S3 multipart.
- Subida por trozos con protocolo propio.

## Decisión
tus en `/uploads`, autorizado por token:
- Metadatos de creación: `runId`, `nodePath`, `sha256` esperado, `size`, `mtime`.
- Staging en disco local (o multipart S3 si el spike lo aconseja). Al completar, el servidor **recalcula el SHA-256** y, si coincide, mueve a `IBlobStore` (si el blob no existía) y crea la `FileVersion` en una transacción.
- Si el hash no coincide, se rechaza la subida y el cliente reintenta.
- Limpieza de subidas abandonadas por caducidad.

## Consecuencias
- Positivas: reanudación estándar; verificación de integridad; motor oculto.
- Negativas: el servidor hace de proxy de bytes (aceptable en LAN/VPN doméstica).

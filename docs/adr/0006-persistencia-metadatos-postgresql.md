# ADR-0006: Metadatos en PostgreSQL con EF Core

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Contexto y problema
El árbol, las versiones, las ACL, los jobs, los tokens y la auditoría necesitan consultas relacionales (herencia, subárboles), transacciones y concurrencia (varios dispositivos subiendo a la vez).

## Opciones consideradas
- **PostgreSQL** (contenedor).
- SQLite (más ligero, pero con escritura concurrente limitada).

## Decisión
PostgreSQL con EF Core y migraciones por módulo (un esquema por módulo). Se usa una tabla de clausura (`NodeClosure`) para herencia y subárboles, y restricciones únicas para nombres por carpeta. Los repositorios se exponen como puertos.

## Consecuencias
- Positivas: integridad transaccional entre versión y referencia de blob; consultas recursivas eficientes; Testcontainers lo soporta de serie.
- Negativas: un contenedor más. La BD es crítica ([ADR-0004](0004-versionado-en-dominio-cas.md)), así que hacen falta dumps programados incluidos en el export DR ([ADR-0019](0019-export-disco-externo.md)).

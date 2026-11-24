# ADR-0002: Monolito modular con arquitectura hexagonal

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Contexto y problema
El requisito es una aplicación modular, independiente de los entornos de ejecución y con integraciones intercambiables (motor S3, nubes externas, proveedor de identidad). El despliegue objetivo es un único portátil doméstico con pocos usuarios.

## Opciones consideradas
1. Microservicios.
2. **Monolito modular con puertos y adaptadores.**
3. Monolito por capas clásico (sin fronteras de módulo).

## Decisión
Opción 2. Un único proceso servidor (`DeviceCloud.Host`) que compone módulos (Identity, Authorization, Storage, Ingest, Backup, Replication, Migration, Approvals, Audit, Settings). Cada módulo tiene `Domain`, `Application` (casos de uso y puertos) e `Infrastructure`. Las integraciones externas son **adaptadores** de puertos definidos en `Application`.

Reglas:
- El dominio no referencia infraestructura ni frameworks web.
- Los adaptadores de entrada (REST, tus, MCP, planificador) solo llaman a casos de uso.
- Los módulos se comunican por interfaces públicas o eventos de dominio en proceso.
- Las reglas de dependencia se verifican con tests de arquitectura (p. ej. NetArchTest/ArchUnitNET).

## Consecuencias
- Positivas: un solo despliegue ligero; adaptadores testeables por contrato; posibilidad de extraer un módulo a servicio si algún día hiciera falta.
- Negativas: exige disciplina en las fronteras; algo más de ceremonia que un CRUD simple.

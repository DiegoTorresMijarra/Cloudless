---
id: 0020
titulo: Registrar eventos de seguridad con una implementación mínima de IAuditLog
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0006, ADR-0009, ADR-0017]
depende_de: [0017]
estado: pendiente
---

## Contexto
El usuario ha decidido que E1 registre los eventos de seguridad de identidad mediante el puerto `IAuditLog` del módulo Audit, con una implementación mínima hasta E3. Ver [identity.md §3.3 y §7.2](../../docs/modules/identity.md#72-catálogo-de-eventos-de-auditoría-de-e1).

## Alcance
- `IAuditLog`, `AuditRecord`, `AuditPrincipal` y `AuditOutcome` en `DeviceCloud.Audit.Contracts` (fachada pública, según la decisión del usuario en Q8, resuelta).
- Implementación mínima en `Audit.Application`/`Audit.Infrastructure`: tabla `audit.audit_entries` (`Id`, `At`, `PrincipalType`, `PrincipalId`, `Action`, `NodeId`, `Details jsonb`), solo inserción, esquema `audit` con sus propias migraciones.
- Catálogo de acciones de identidad como constantes en `Identity.Contracts` (`IdentityAuditActions`).
- Sanitizado: `Details` rechaza claves de una lista negra (`password`, `token`, `code`, `secret`, `authorization`) para que ningún caso de uso pueda filtrar secretos por error.
- La escritura va en su propia transacción tras el commit del caso de uso; si falla, se registra un error en el log y la operación no se deshace (decisión local).

## Fuera de alcance
- Consulta, filtros, retención y pantalla de auditoría (E3).
- Auditoría de acciones sobre Nodos y de llamadas MCP (E3, E8).
- Outbox transaccional (E3 si se decide).

## Criterios de aceptación
```gherkin
Escenario: registrar un evento
  Dado el módulo Audit con PostgreSQL
  Cuando Identity registra "identity.login.failed" con principal anónimo y motivo "bad_password"
  Entonces existe una fila con esa acción, el resultado Failed, la dirección de origen y la fecha

Escenario: intento de registrar un secreto
  Dado un AuditRecord cuyo Details contiene la clave "password"
  Cuando se llama a RecordAsync
  Entonces se lanza una excepción de programación y no se escribe nada

Escenario: fallo de la base de auditoría
  Dado que la tabla de auditoría no está disponible
  Cuando un caso de uso de identidad termina correctamente
  Entonces la operación de negocio queda confirmada y se registra un error estructurado con la acción perdida

Escenario: la auditoría es solo de inserción
  Dado el puerto IAuditLog
  Cuando se inspecciona su contrato
  Entonces no expone operaciones de modificación ni de borrado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Sanitizado de `Details`; mapeo de `AuditRecord` a `AuditEntry` |
| Integración | Inserción real en PostgreSQL (Testcontainers); fallo de BD no propaga |
| Arquitectura | Identity solo referencia `DeviceCloud.Audit.Contracts` del módulo Audit |

## Notas de diseño
- `Outcome`, `TargetId` y `SourceAddress` se guardan en `Details` para respetar `AuditEntry` de la arquitectura §3 (decisión local).
- En los tests de los demás issues de E1 se usa un fake de `IAuditLog` que captura los registros.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

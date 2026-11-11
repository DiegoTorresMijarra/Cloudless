---
id: 0262
titulo: Aplicar el alcance de la concesión a las Sesiones OAuthClient en Authorization
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0035, ADR-0023, ADR-0025]
depende_de: [0078, 0092, 0259]
estado: pendiente
---

## Contexto
Con la concesión (0259), una Sesión `OAuthClient` llega con `Scope`. Authorization le aplica el mismo filtro que a un Token (paso 3.2), con un motivo de denegación nuevo y fallando cerrado si no hay alcance. Ver [authorization.md §16.1](../../docs/modules/authorization.md#161-alcance-de-las-sesiones-oauthclient).

## Alcance
- `AccessEvaluator`: paso 3.2 para Tokens **y** Sesiones `OAuthClient`; `DenialReason.OutOfClientGrant` (aditivo); `Scope = null` en una Sesión `OAuthClient` → denegado para todo Nodo.
- `IAuthorizationQueries.AuthorizeManyAsync` y `GetEffectiveActionsAsync` con el mismo filtro.
- Tabla A de verdad ampliada y oráculo de 0075 actualizados.

## Fuera de alcance
- Construir el `Scope` (0259). Traducción a `403`/`404` (sin cambios, 0139).

## Criterios de aceptación
```gherkin
Escenario: dentro del alcance
  Dado una Sesión OAuthClient de "ana" con concesión [Fotos] y [read]
  Cuando se autoriza read sobre "Fotos/2024/playa.jpg" del Espacio propio de "ana"
  Entonces Allowed con base Owner

Escenario: acción fuera del alcance
  Dado la misma Sesión
  Cuando se autoriza write sobre "Fotos/2024"
  Entonces Denied(OutOfClientGrant)

Escenario: Nodo fuera del alcance
  Cuando se autoriza read sobre "Documentos/nomina.pdf"
  Entonces Denied(OutOfClientGrant)

Escenario: alcance que supera los permisos del usuario
  Dado una concesión de "ana" con [read, write] sobre una carpeta de "luis" donde "ana" solo tiene read por ACE
  Cuando se autoriza write sobre esa carpeta
  Entonces Denied(NotGrantedByAce)

Escenario: superadmin por OAuth
  Dado una Sesión OAuthClient del superadmin con concesión sobre su Espacio personal
  Cuando se autoriza read sobre un Nodo del Espacio de "ana" que no está en la concesión
  Entonces Denied(OutOfClientGrant) y no se audita storage.superadmin.access

Escenario: Sesión sin alcance
  Dado un CurrentPrincipal OAuthClient con Scope null (fixture)
  Cuando se autoriza read sobre cualquier Nodo
  Entonces Denied(OutOfClientGrant)

Escenario: acción sensible
  Dado una concesión que (por fixture en BD) incluyera share
  Cuando se autoriza share
  Entonces Denied(SensitiveActionNotAllowed), porque el paso 3.1 va antes
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla A ampliada y propiedad: el resultado para una Sesión `OAuthClient` con alcance S es el de un Token con el mismo alcance |
| Contrato | Suite de `IAuthorizationService` (0092) con las filas nuevas |
| Integración | Lote de 500 Nodos con una Sesión `OAuthClient` (mismo objetivo de 0094) |

## Notas de diseño
- Nota de cambio en 0078 (el filtro se amplía a las Sesiones `OAuthClient`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

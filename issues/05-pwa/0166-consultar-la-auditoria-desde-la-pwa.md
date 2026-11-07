---
id: 0166
titulo: Consultar la auditoría desde la PWA con filtros por rol
epica: E5 PWA
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0023, ADR-0027]
depende_de: [0036, 0090, 0153]
estado: pendiente
---

## Contexto
E3 dejó la consulta de auditoría con alcance por rol (0090): el superadmin ve todo y un admin, su alcance (Q57, Q53), con el filtro `targetCreatedBy` para revisar las acciones de un admin sobre los usuarios que creó (Q62). El visor es de E5. Ver [authorization.md §8.4](../../docs/modules/authorization.md#84-consulta) y [pwa.md §8](../../docs/modules/pwa.md#8-administración-compartir-y-cuenta).

## Alcance
- `/admin/audit`: filtros (fechas, acción o prefijo, tipo y id del principal, Nodo, Espacio, objetivo, `targetCreatedBy`, resultado), lista virtual por cursor con fecha, principal, acción, resultado y repeticiones (`repeatCount`).
- Detalle de una entrada con `details` como pares clave-valor en texto (nunca HTML).
- Atajo «Acciones de este admin sobre usuarios que creó» desde el detalle de un admin (superadmin).
- Mensaje para `invalid_audit_query` (rango demasiado amplio).

## Fuera de alcance
- Exportar la auditoría (E10, si se pide).

## Criterios de aceptación
```gherkin
Escenario: el superadmin filtra por prefijo de acción
  Dado entradas storage.node.moved y identity.login.succeeded
  Cuando el superadmin filtra por "storage.*"
  Entonces solo ve las de Storage, de la más reciente a la más antigua

Escenario: detalles con texto peligroso
  Dado una entrada cuyo details contiene un nombre de fichero "<img src=x onerror=alert(1)>"
  Cuando el superadmin abre su detalle
  Entonces ve el texto literal y no se ejecuta nada

Escenario: error, rango demasiado amplio
  Dado el superadmin
  Cuando pide un rango de 5 años
  Entonces ve el mensaje de invalid_audit_query con el máximo permitido

Escenario: permiso denegado, el alcance de un admin
  Dado "marta" (admin) con "pablo" asignado y entradas de "pablo" y de "ana"
  Cuando abre /admin/audit
  Entonces solo ve las de su alcance, no las de "ana"

Escenario: permiso denegado a un user
  Dado "pablo" con rol user
  Cuando navega a /admin/audit
  Entonces vuelve a /files con el aviso de permiso denegado y la API responde 403

Escenario: accesibilidad
  Dado el visor con resultados
  Cuando se recorre con el teclado
  Entonces axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Construcción de la consulta desde los filtros; presentación de `details` |
| E2E (Playwright) | Los escenarios |

## Notas de diseño
- Consultar la auditoría no se audita (authorization.md §8.4).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

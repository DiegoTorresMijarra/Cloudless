---
id: 0447
titulo: Cubrir la auditoría de E11
epica: E11 Réplica
tipo: test
tamaño: S
adrs: [ADR-0007, ADR-0043, ADR-0044]
depende_de: [0396, 0436, 0440, 0441]
estado: pendiente
---

## Contexto
Catálogo de auditoría de [replication-s3.md §20](../../docs/modules/replication-s3.md#20-eventos-auditoría-avisos-y-panel-de-salud).

## Alcance
- Test de catálogo: cada acción `replication.replica.*` se escribe en su caso de uso con el principal correcto (usuario, aprobador con `approvalId` o Sistema) y con los `Details` de la tabla.
- Ninguna entrada lleva credenciales, la clave, el kit, el endpoint completo ni el prefijo; el host sí.
- `replication.restore.completed` con `source = replica`; `storage.version.created` con `origin = replica_restore`; `storage.superadmin.access` cuando el superadmin explora o restaura desde la réplica con sus bases; `replication.replica.kit.checked`; `replication.replica.target.attached` con el modo (`readonly` o relevo).

## Fuera de alcance
- Las búsquedas de secretos en logs (0443).

## Criterios de aceptación
```gherkin
Escenario: catálogo completo
  Cuando se ejecutan todos los casos de uso de E11
  Entonces cada acción del catálogo aparece al menos una vez con su principal

Escenario: aprobación
  Dado un vínculo añadido por configure_replication
  Cuando se consulta la auditoría
  Entonces replication.replica.binding.added lleva el approvalId y el aprobador

Escenario: sin secretos
  Cuando se leen todas las entradas generadas
  Entonces ninguna contiene credenciales, la clave ni el prefijo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Catálogo de auditoría con PostgreSQL |

## Notas de diseño
- Mismo patrón que 0396.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

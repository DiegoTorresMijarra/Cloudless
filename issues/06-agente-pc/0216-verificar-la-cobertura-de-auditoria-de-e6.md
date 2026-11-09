---
id: 0216
titulo: Verificar la cobertura de auditoría de E6
epica: E6 Agente PC
tipo: test
tamaño: S
adrs: [ADR-0017, ADR-0007]
depende_de: [0090, 0179, 0181, 0182, 0185]
estado: pendiente
---

## Contexto
E6 añade acciones auditadas en Backup e Identity y una agregada para las descargas de la restauración. Como en 0128 y 0177, un issue comprueba que todas se registran con su principal y sin datos sensibles. Ver [backup.md §15.6](../../docs/modules/backup.md#156-auditoría-de-e6) e [identity.md §13.2](../../docs/modules/identity.md#132-auditoría-de-e6).

## Alcance
- Test de integración que recorre las acciones de E6 y comprueba la entrada de auditoría: `backup.device_settings.updated` (valor anterior y nuevo), `backup.restore.content_read` (agregada, con `count` y `bytes`), `backup.access.denied` en restauración y ajustes, `identity.device.unlinked` (`revoke`).
- Comprobación de que ninguna entrada contiene `ClientPath`, rutas locales, hashes de ficheros, tokens ni el código de vinculación.
- Las acciones aparecen en la consulta de auditoría (0090) para el propietario y para el admin gestor según su alcance.

## Fuera de alcance
- Acciones de E1–E5 (0128, 0177).

## Criterios de aceptación
```gherkin
Escenario: cada acción de E6 deja su entrada
  Dado un recorrido que cambia el límite de subida, restaura 20 ficheros, intenta leer un Nodo ajeno y desvincula
  Cuando se consulta la auditoría
  Entonces hay una entrada de cada acción con su principal (usuario o Dispositivo) y una sola backup.restore.content_read con count 20

Escenario: sin datos sensibles
  Dado las entradas anteriores
  Cuando se buscan rutas locales, tokens o el código de vinculación en Details
  Entonces no aparecen

Escenario: permiso denegado en la consulta
  Dado un usuario sin relación con el propietario del Dispositivo
  Cuando consulta la auditoría
  Entonces no ve esas entradas

Escenario: error, auditoría no disponible
  Dado un IAuditLog que falla al escribir
  Cuando se cambia el límite de subida
  Entonces el cambio se mantiene (la auditoría se escribe tras el commit) y el fallo queda en el log del servidor
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Recorrido completo con PostgreSQL y la consulta de 0090 |

## Notas de diseño
- Mismo criterio que E4: la auditoría se escribe tras el commit y como mucho una vez (Q36).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

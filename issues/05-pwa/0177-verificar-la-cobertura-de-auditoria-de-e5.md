---
id: 0177
titulo: Verificar la cobertura de auditoría de E5
epica: E5 PWA
tipo: test
tamaño: S
adrs: [ADR-0007, ADR-0017, ADR-0025, ADR-0029]
depende_de: [0090, 0137, 0142, 0144, 0147, 0151]
estado: pendiente
---

## Contexto
Todas las mutaciones se auditan (arquitectura §4) y el acceso privilegiado del superadmin y del admin asignado también. E5 añade acciones nuevas (`settings.*`, `storage.node.moved_in`, `storage.zip.prepared`, `identity.security_notice.acknowledged`) y caminos nuevos para las existentes (subida interactiva, movimiento entre Espacios). Como 0071, 0096 y 0128 en sus épicas, este issue comprueba la cobertura.

## Alcance
- Un test por acción nueva de E5 y por camino nuevo, que provoca la operación por HTTP y comprueba la entrada con `GET /api/admin/audit` (principal, acción, resultado, `SpaceId`, `TargetId`, `Details` sin secretos, sin tickets ni rutas del Dispositivo).
- Visibilidad: el admin de cada Espacio ve las entradas de un movimiento entre Espacios que le tocan (`moved` en el origen, `moved_in` en el destino); las de `settings.*` solo el superadmin.
- Denegaciones de E5 (`settings.access.denied`, `storage.access.denied` de las rutas nuevas, `backup.access.denied` de las consultas de superadmin, `ingest.access.denied` de las interactivas), agregadas como en 0089.

## Fuera de alcance
- Lecturas que no se auditan (búsqueda, paneles, consultas de reservas).

## Criterios de aceptación
```gherkin
Escenario: cambio de ajuste con valor anterior y nuevo
  Dado el superadmin
  Cuando cambia Storage:DefaultTrashDays de 30 a 14
  Entonces hay una entrada settings.changed con oldValue 30 y newValue 14, visible solo para el superadmin

Escenario: movimiento entre Espacios visible en los dos lados
  Dado "marta" admin de "Lucía" y "jorge" admin de "Fotos familia"
  Cuando "lucia" mueve "Viajes" de "Lucía" a "Fotos familia"
  Entonces "marta" ve storage.node.moved y "jorge" ve storage.node.moved_in

Escenario: subida interactiva auditada por Versión
  Dado una subida interactiva de "lucia" completada
  Cuando se consulta la auditoría
  Entonces hay storage.version.created con principal usuario "lucia" y ningún ticket ni ruta local en Details

Escenario: error, ninguna entrada contiene un ticket
  Dado varias descargas con tickets
  Cuando se buscan los tickets en toda la tabla de auditoría y en los logs
  Entonces no aparecen

Escenario: permiso denegado auditado y agregado
  Dado un admin que llama 20 veces seguidas a PUT /api/admin/settings/Storage:DefaultTrashDays
  Cuando se consulta la auditoría
  Entonces hay una entrada settings.access.denied con repeatCount 20 dentro de la ventana de agregación
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Los escenarios y la tabla de acciones nuevas de E5 contra la consulta de 0090 |

## Notas de diseño
- La lista de acciones nuevas sale de settings.md §8, storage.md §12, identity.md §12.3 y backup.md §14.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

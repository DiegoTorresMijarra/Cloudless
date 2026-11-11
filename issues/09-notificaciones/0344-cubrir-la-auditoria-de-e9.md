---
id: 0344
titulo: Cubrir la auditoría de E9 sin URLs, temas ni secretos
epica: E9 Notificaciones
tipo: test
tamaño: S
adrs: [ADR-0038, ADR-0007]
depende_de: [0090, 0315, 0329, 0331, 0332, 0334]
estado: pendiente
---

## Contexto
Catálogo de auditoría de [notifications.md §12](../../docs/modules/notifications.md#12-eventos-y-auditoría).

## Alcance
- Cada acción del catálogo se escribe con su principal y su resultado, con `Details.host` como mucho; las denegaciones se agregan (0089).
- La consulta por rol (0090) muestra las acciones de Notifications al propio usuario y al superadmin, no al admin gestor salvo las de sus asignados según E3.

## Fuera de alcance
- Nada nuevo en la consulta de auditoría.

## Criterios de aceptación
```gherkin
Escenario: cobertura
  Cuando se ejecuta cada caso de uso de §6 que muta algo
  Entonces existe su entrada de auditoría con principal y resultado

Escenario: sin secretos
  Cuando se buscan en audit_entries la URL completa, el tema de ntfy, el token, el secreto y la clave VAPID
  Entonces no aparecen

Escenario: permiso denegado agregado
  Cuando "pedro" pide 50 veces un canal de "ana"
  Entonces hay una entrada agregada notifications.access.denied con el recuento

Escenario: error, la auditoría falla
  Dado IAuditLog que falla
  Cuando se crea un canal
  Entonces el canal se crea y el fallo queda en el log
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Cobertura y búsqueda de secretos en la tabla y en los logs |

## Notas de diseño
- Las entregas no se auditan una a una.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

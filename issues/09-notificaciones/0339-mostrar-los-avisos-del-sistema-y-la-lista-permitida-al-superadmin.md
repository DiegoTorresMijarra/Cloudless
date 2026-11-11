---
id: 0339
titulo: Mostrar al superadmin las estadísticas de avisos, la rotación VAPID y el editor de la lista permitida
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0029, ADR-0038, ADR-0025]
depende_de: [0167, 0315, 0331, 0338]
estado: pendiente
---

## Contexto
Decisión del usuario: el superadmin configura la lista permitida (ajuste de negocio) y sus canales del sistema. Ver [pwa.md §17.1](../../docs/modules/pwa.md#171-rutas-nuevas) y [settings.md §14](../../docs/modules/settings.md#14-ampliaciones-de-e9).

## Alcance
- `/admin/notifications`: estadísticas (`GET /api/admin/notifications/stats`, sin URLs ni usuarios), clave VAPID vigente y «Rotar claves» con confirmación que explica que los navegadores se volverán a suscribir.
- Editor del tipo `destination-list` en `/admin/settings`: filas con CIDR, puertos y nota; validación en el cliente y errores del servidor por regla; aviso fijo sobre los riesgos de permitir *loopback*.
- `GetNotificationStats` en el servidor (superadmin en `Pwa`).

## Fuera de alcance
- Canales del propio superadmin (0338).

## Criterios de aceptación
```gherkin
Escenario: añadir una entrada
  Cuando el superadmin añade 192.168.1.10/32 con el puerto 8443
  Entonces se guarda con If-Match y la pantalla muestra el origen «editado» con quién y cuándo

Escenario: error, rango no permitido
  Cuando añade 169.254.169.254/32
  Entonces la fila muestra «Ese rango no se puede permitir» (cidr_not_private)

Escenario: permiso denegado a un admin
  Dado "marta" (admin)
  Cuando navega a /admin/notifications
  Entonces vuelve al inicio con «No tienes permiso para ver esta página» y la API responde 403 superadmin_required

Escenario: rotar claves
  Cuando el superadmin confirma la rotación
  Entonces la pantalla muestra la clave nueva y la fecha
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Vitest) | Editor de la lista y su validación |
| E2E | Pantallas con axe; permiso denegado |

## Notas de diseño
- La pantalla genérica de ajustes (0167) delega en este editor solo para el tipo nuevo.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

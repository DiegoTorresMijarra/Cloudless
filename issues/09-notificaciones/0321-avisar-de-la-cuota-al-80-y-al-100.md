---
id: 0321
titulo: Avisar de la cuota al 80 % y al 100 % al usuario o al propietario del Espacio
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0038, ADR-0004]
depende_de: [0056, 0316]
estado: pendiente
---

## Contexto
Decisión del usuario (Q3 y E9): aviso al 80 % y al 100 %. Storage ya publica `QuotaThresholdReached` una vez por cruce. Ver [storage.md §15.3](../../docs/modules/storage.md#153-cuotas).

## Alcance
- `IStorageEventHandler<QuotaThresholdReached>` → `quota.threshold`: ámbito `User`, ese usuario (enlace `files`); ámbito `Space`, el propietario actual del Espacio (enlace `space`).
- `GetSpaceSummaryAsync` en `IStorageQueries` si no existe (aditivo).

## Fuera de alcance
- Cambiar cuándo publica Storage.

## Criterios de aceptación
```gherkin
Escenario: cuota del usuario
  Cuando se publica QuotaThresholdReached(User, ana, 80)
  Entonces "ana" recibe «Has usado el 80 % de tu cuota»

Escenario: cuota del Espacio
  Dado el Espacio "Familia" de "ana"
  Cuando se publica QuotaThresholdReached(Space, Familia, 100)
  Entonces "ana" recibe «El Espacio «Familia» ha llegado al 100 % de su cuota» con enlace a /files/{rootNodeId}

Escenario: permiso denegado, quien sube no es el propietario
  Dado "pedro", con escritura en "Familia", que provoca el cruce
  Cuando se publica el evento del Espacio
  Entonces "pedro" no recibe el aviso del Espacio

Escenario: error, Espacio eliminado
  Dado un Espacio en Deleting
  Cuando llega su evento
  Entonces no se crea aviso y el manejador no falla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Ámbito × umbral × estado del Espacio |

## Notas de diseño
- Sin `RenotifyAfter`: Storage ya avisa una vez por cruce.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

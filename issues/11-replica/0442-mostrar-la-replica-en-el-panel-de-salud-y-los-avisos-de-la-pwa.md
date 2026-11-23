---
id: 0442
titulo: Mostrar la réplica en el panel de salud y los avisos nuevos en la PWA
epica: E11 Réplica
tipo: feature
tamaño: S
adrs: [ADR-0020, ADR-0044]
depende_de: [0391, 0433, 0439]
estado: pendiente
---

## Contexto
Decisión del usuario: los errores de la réplica van al panel de salud; los avisos nuevos llegan al centro de avisos. Ver [pwa.md §19.1](../../docs/modules/pwa.md#191-rutas-nuevas) y [backup.md §20](../../docs/modules/backup.md#20-ampliaciones-de-e11).

## Alcance
- Sección «Réplica» de `/admin/health`: Destinos con estado, modo de acceso, kit, Object Lock (modo y fin de la retención), credenciales rechazadas, proveedor por detrás, reconciliación, retenciones y Blobs liberados en 30 días, y vínculos con su última Ejecución y atraso; estado del GC frente a las retenciones (modo seguro); enlaces a `/replicas/:targetId` y a los informes.
- Iconos y textos de los tipos `replica.*` (también `replica.target_disabled` y `replica.provider_behind`) en el centro de avisos; enlaces `replica-target` y `replica-run`.

## Fuera de alcance
- API (0432), avisos en el servidor (0433).

## Criterios de aceptación
```gherkin
Escenario: credenciales rechazadas
  Dado un Destino con credenciales rechazadas
  Cuando el superadmin abre el panel de salud
  Entonces la sección «Réplica» lo muestra en rojo con «Credenciales rechazadas desde {fecha}»

Escenario: Blobs liberados
  Dado 12 Blobs liberados este mes
  Cuando abre el panel
  Entonces ve el recuento y el tamaño

Escenario: aviso
  Cuando llega replica.overdue
  Entonces el centro de avisos lo muestra y su enlace abre el Destino

Escenario: permiso denegado
  Dado un admin en el panel de salud
  Cuando lo abre
  Entonces no ve la sección «Réplica»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (PWA) | Sección y enlaces |
| E2E | Lo cubre 0446 |

## Notas de diseño
- Sin rutas ni nombres de ficheros (como la API).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

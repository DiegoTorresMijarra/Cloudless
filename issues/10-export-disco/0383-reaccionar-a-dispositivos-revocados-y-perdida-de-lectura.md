---
id: 0383
titulo: Reaccionar a Dispositivos revocados, usuarios desactivados, raíces purgadas y pérdida de lectura
epica: E10 Export a disco externo
tipo: feature
tamaño: S
adrs: [ADR-0041, ADR-0019]
depende_de: [0376, 0382]
estado: pendiente
---

## Contexto
Casos límite de [replication.md §12.1 y §14](../../docs/modules/replication.md#14-riesgos-y-casos-límite).

## Alcance
- Manejadores en Replication: `DeviceRevoked` → `Disabled(device_revoked)` (definitivo) y Ejecución activa `Cancelled`; `UserDeactivated` → `Disabled(owner_deactivated)` y `UserReactivated` → `Active`, **solo en los Destinos de un PC** (`Location = Device`; los del servidor son de la instancia y no cambian); `SpaceDeleted` y `NodePurged` → quitar raíces y, sin raíces, `Disabled(scope_empty)`.
- Reconciliación diaria por si se perdió un evento.
- Pérdida de `read` entre exports: cubierta por el inventario (0376) y la papelera del disco (0381); aquí, prueba de extremo a extremo en el servidor.

## Fuera de alcance
- Avisos (0387).

## Criterios de aceptación
```gherkin
Escenario: Dispositivo revocado
  Dado un Destino del portátil con una Ejecución en curso
  Cuando "ana" revoca el portátil
  Entonces el Destino queda Disabled(device_revoked), la Ejecución Cancelled y el agente recibe 401

Escenario: raíz purgada
  Dado un Destino cuya única raíz se purga de la papelera
  Entonces el Destino queda Disabled(scope_empty)

Escenario: superadmin desactivado
  Dado un Destino del servidor registrado por un superadmin que se desactiva
  Entonces el Destino sigue Active

Escenario: permiso denegado, rehabilitar un Destino revocado
  Cuando "ana" intenta activar un Destino Disabled(device_revoked)
  Entonces 409 device_not_eligible

Escenario: error, evento perdido
  Dado un DeviceRevoked que no se procesó
  Cuando corre la reconciliación
  Entonces el Destino queda Disabled(device_revoked)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Manejadores y reconciliación |
| Integración | Revocación durante una Ejecución con el servidor en proceso |

## Notas de diseño
- Manejadores idempotentes (Q36).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

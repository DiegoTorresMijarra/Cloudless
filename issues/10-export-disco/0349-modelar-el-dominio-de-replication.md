---
id: 0349
titulo: Modelar el dominio de Replication con Destinos de export, perfiles, vínculos y Ejecuciones de export
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0015, ADR-0019, ADR-0040]
depende_de: []
estado: pendiente
---

## Contexto
Primer issue de E10. El módulo Replication existe vacío desde la Fase 0. Ver [replication.md §1 y §2](../../docs/modules/replication.md#2-modelo-de-datos).

## Alcance
- `DeviceCloud.Replication.Domain`: `ReplicationTarget` (Destino de export) con su perfil por defecto, disparo, pauta, verificación, papelera del disco y atraso; `ReplicationBinding`; `ExportRun` con su máquina de estados (§2.4); `ExportMarker` y la tabla de validación del marcador (§5.2) como función pura.
- Reglas del perfil de §2.2 (servidor completo solo en el servidor, volcado solo con servidor completo, raíces 1–50 sin anidar, `Encrypt = false`, cron con zona, rangos) con sus códigos.
- Estados del Destino (§2.3) y transiciones permitidas; eventos de dominio de §12.1 como registros.

## Fuera de alcance
- Persistencia (0350), comprobaciones que necesitan otros módulos (permisos, existencia de Nodos: 0361, 0375).

## Criterios de aceptación
```gherkin
Escenario: perfil válido del servidor
  Dado un Destino del servidor con alcance "servidor completo", Versiones "todas" y volcado
  Cuando se valida el perfil
  Entonces es válido y tiene un único vínculo con RootNodeId nulo y modo WithVersions

Escenario: volcado sin servidor completo
  Dado un perfil con alcance de dos carpetas y volcado
  Cuando se valida
  Entonces falla con invalid_profile y el motivo dump_requires_full_server

Escenario: permiso denegado, servidor completo en un PC
  Dado un Destino con ubicación Device
  Cuando se pide alcance "servidor completo"
  Entonces falla con invalid_profile y el motivo full_server_server_only

Escenario: raíces anidadas
  Dado un perfil cuyas raíces son una carpeta y una subcarpeta suya
  Cuando se valida con los antepasados que da el llamante
  Entonces falla con scope_nested

Escenario: cifrado pedido
  Cuando se crea un Destino con Encrypt = true
  Entonces falla con encryption_not_available

Escenario: transición no permitida
  Dada una Ejecución Completed
  Cuando se intenta pasarla a Running
  Entonces el dominio lo rechaza

Escenario: marcador copiado
  Dado un marcador con el targetId y el registrationId de un Destino activo y otra identidad del sistema de ficheros
  Cuando se valida
  Entonces el resultado es IdentityMismatch
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tabla de reglas del perfil, tabla del marcador (§5.2), máquinas de estados del Destino y de la Ejecución (transiciones válidas e inválidas) |

## Notas de diseño
- Los valores por defecto se reciben al crear (los lee el caso de uso de Settings); el dominio solo valida rangos.
- `ReplicaState` no tiene entidad: lo lee la sesión del puerto (ADR-0040).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

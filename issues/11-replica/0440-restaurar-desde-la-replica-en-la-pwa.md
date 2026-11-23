---
id: 0440
titulo: Restaurar desde la réplica en la PWA, para el superadmin y para los usuarios con permisos
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0027, ADR-0007]
depende_de: [0429, 0439]
estado: pendiente
---

## Contexto
Decisión del usuario: restaurar Nodos sueltos desde la PWA a un Espacio desde la réplica. En la revisión del PR #23 (U3, resuelve Q132): puede hacerlo cualquier usuario con `restore` + `read` sobre el Nodo. Conectar, reconectar y dar de baja van en 0441. Ver [pwa.md §19.1](../../docs/modules/pwa.md#191-rutas-nuevas).

## Alcance
- Acción «Restaurar desde la réplica» en el detalle de un fichero o carpeta del explorador de E5, visible solo con `read` y `restore`: lista los Destinos con copia (`GET /api/replication/nodes/{nodeId}/copies`) y sus Versiones, y abre el explorador en ese Nodo.
- `/replicas/:targetId/browse`: explorador con estado frente al servidor y fecha de purga remota (al usuario, solo lo que podría restaurar), Versiones de un fichero, selección y «Restaurar en…» con el selector de carpeta de E5 (solo carpetas con `write`).
- `/replicas/restores/:jobId` con progreso, informe e incidencias, y cancelar; accesible a quien lo pidió y al superadmin.
- Mensaje previo: «La copia se descargará del proveedor de la réplica» (siempre se descarga, U3).
- axe en claro y oscuro.

## Fuera de alcance
- Conectar, reconectar y baja (0441). Panel de salud y avisos (0442).

## Criterios de aceptación
```gherkin
Escenario: usuario restaura su fichero
  Dado ana con read y restore sobre /Familia/Fotos y un fichero borrado que sigue en la réplica
  Cuando abre la carpeta, pulsa «Restaurar desde la réplica», elige el fichero y lo restaura en /Familia/Fotos
  Entonces ve el trabajo en curso y al final su informe con el fichero restaurado

Escenario: superadmin restaura una carpeta
  Dado una carpeta borrada en el servidor que sigue en la réplica
  Cuando el superadmin la restaura en /Familia
  Entonces ve el trabajo y el informe

Escenario: cuota insuficiente
  Cuando la restauración no cabe en la cuota del destino
  Entonces ve «No hay cuota suficiente» antes de empezar

Escenario: permiso denegado
  Dado luis con read pero sin restore sobre /Familia/Fotos
  Cuando abre el detalle de un fichero de esa carpeta
  Entonces no ve la acción «Restaurar desde la réplica», y si navega a la URL del explorador ve «No encontrado»

Escenario: Nodos que no puede restaurar
  Dado una carpeta de la réplica con un fichero purgado que tenía una ACE propia
  Cuando ana la explora
  Entonces ese fichero no aparece
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (PWA) | Acción en el detalle, explorador, selección, guardas por permiso |
| E2E | Lo cubre 0446 |

## Notas de diseño
- La PWA no decide permisos: muestra lo que devuelve la API (regla del `404`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0390
titulo: Mostrar Ejecuciones e informes de export en la PWA y lanzar con el perfil sobrescrito
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0027]
depende_de: [0369, 0389]
estado: pendiente
---

## Contexto
ADR-0019: verificación e informe en la PWA; cada ejecución manual puede sobrescribir el perfil. Ver [pwa.md §18.1](../../docs/modules/pwa.md#181-rutas-nuevas).

## Alcance
- Lista de Ejecuciones en `/exports/:targetId`, «Exportar ahora» con perfil sobrescrito opcional (alcance, Versiones, volcado con contraseña), «Verificar todo», «Cancelar».
- `/exports/runs/:runId`: estado, motivo traducido, recuentos (escritos, sin cambios, movidos, a la papelera, purgados, codificados, CAS), verificación, aviso de rutas largas para Windows e incidencias por páginas.
- Textos como dato (sin `[innerHTML]`).

## Fuera de alcance
- Panel de salud (0391).

## Criterios de aceptación
```gherkin
Escenario: informe
  Dada una Ejecución CompletedWithErrors con 2 verify_mismatch
  Cuando "ana" abre su informe
  Entonces ve los recuentos, «2 ficheros no superaron la verificación» y las dos incidencias

Escenario: exportar ahora con otro perfil
  Cuando "ana" exporta ahora solo "Fotos/2026" con Versiones "todas"
  Entonces se lanza con ese override y el perfil por defecto no cambia

Escenario: permiso denegado, informe ajeno
  Cuando "luis" abre /exports/runs/{runId} de "ana"
  Entonces ve «no existe» y vuelve a /exports

Escenario: error, export en curso
  Cuando pulsa «Exportar ahora» con una Ejecución activa
  Entonces ve «Ya hay un export en curso en este disco»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Componentes | Informe, *override*, cancelar, errores, axe |

## Notas de diseño
- Las rutas de las incidencias se muestran como texto plano truncado.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0391
titulo: Mostrar el export en el panel de salud y los avisos nuevos en la PWA
epica: E10 Export a disco externo
tipo: feature
tamaño: S
adrs: [ADR-0027, ADR-0038]
depende_de: [0168, 0338, 0387, 0388]
estado: pendiente
---

## Contexto
Decisión del usuario: los errores del export en el panel de salud del superadmin y los avisos nuevos. Ver [pwa.md §18.1](../../docs/modules/pwa.md#181-rutas-nuevas).

## Alcance
- Sección «Export a disco» en `/admin/health` con los Destinos que fallan, están atrasados o casi llenos, el marcador no reconocido y la compatibilidad de `pg_dump`.
- Tipos `export.*` en las preferencias de `/account/notifications` (el éxito, marcado «solo en el centro de avisos») y enlaces `export-target` y `export-run` desde el centro de avisos.

## Fuera de alcance
- Servidor (0387, 0388).

## Criterios de aceptación
```gherkin
Escenario: panel
  Dado un Destino del servidor que falló por disco lleno
  Cuando el superadmin abre /admin/health
  Entonces ve el Destino en «Export a disco» con el motivo «disco lleno»

Escenario: preferencias
  Cuando "ana" abre /account/notifications
  Entonces ve «Export fallido», «Export atrasado», «Disco de export casi lleno» y «Export completado (solo en el centro de avisos)»

Escenario: permiso denegado, admin
  Cuando "marta" (admin) abre /admin/health
  Entonces vuelve al inicio con «No tienes permiso para ver esta página»

Escenario: error, panel no disponible
  Cuando la API responde 503
  Entonces la sección muestra «No se pudo cargar» sin romper el resto del panel
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Componentes | Sección del panel, preferencias, enlaces, axe |

## Notas de diseño
- Sin cambios en el código genérico del centro de avisos: solo rutas nuevas de la lista cerrada.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0345
titulo: Probar en el emulador los avisos del servidor de extremo a extremo
epica: E9 Notificaciones
tipo: test
tamaño: S
adrs: [ADR-0039, ADR-0017]
depende_de: [0254, 0341]
estado: pendiente
---

## Contexto
La base de E2E en el emulador de E7 (0254) se amplía con el canal Android. Ver [app-android.md §19](../../docs/modules/app-android.md#19-ampliaciones-de-e9).

## Alcance
- En el emulador contra el servidor en contenedor: activar «Avisos en este móvil», provocar un aviso (aprobación o cuota), forzar el tick y comprobar la notificación y el acuse; tocarla con UI Automator.

## Fuera de alcance
- Medición en el móvil real (S3).

## Criterios de aceptación
```gherkin
Escenario: aviso en el móvil
  Dado la app vinculada y el canal activado
  Cuando se crea un aviso quota.threshold para su usuario y se fuerza el tick
  Entonces aparece en «Avisos del servidor» y tocarla abre /files

Escenario: permiso denegado, Dispositivo revocado
  Cuando el usuario revoca el Dispositivo desde la PWA
  Entonces el siguiente tick no recibe nada y el canal ya no existe

Escenario: error, servidor caído
  Dado el servidor parado
  Cuando corre el tick
  Entonces no se muestra nada, la app no falla y serverNotices.lastError lo indica
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración (emulador) | Los escenarios con UI Automator |

## Notas de diseño
- Se fuerza el tick con las utilidades de prueba de WorkManager de 0254.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

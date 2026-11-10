---
id: 0255
titulo: Probar la recuperación de la app tras la muerte del proceso, la cancelación de WorkManager y Doze
epica: E7 App Android
tipo: test
tamaño: M
adrs: [ADR-0010, ADR-0017, ADR-0033]
depende_de: [0243, 0254]
estado: pendiente
---

## Contexto
Lo que Android hace a una app en segundo plano: matar el proceso, parar trabajos, Doze, `onTimeout`. Ver [app-android.md §7 y §12](../../docs/modules/app-android.md#12-ciclo-de-vida-y-recuperación-tras-fallos).

## Alcance
- Sobre el *job* de 0254: proceso matado (`am kill`, `am force-stop` y reapertura) en cada fase (escaneo, lotes, cierre, subida, tras el último `PATCH`, `complete`); trabajo parado (restricción perdida, `onStopped`); Doze forzado (`dumpsys deviceidle force-idle`) y salida; `onTimeout` simulado; dos trabajos a la vez; corte entre recibir y guardar el refresh (punto de inyección de pruebas en la compilación de depuración); base corrupta; reinicio del emulador.
- Comprobación en el servidor tras cada caso: sin duplicados, sin borrados indebidos, la Ejecución termina o continúa.
- Medida de **muerte → reanudación**: desde `am kill` durante una subida hasta el primer `PATCH` del tramo relanzado, menos de 1 min (**propuesta local**; la concesión del arranque anterior queda libre al momento, revisión del PR #16, N5).

## Fuera de alcance
- Medidas reales en el móvil del usuario (0257).

## Criterios de aceptación
```gherkin
Escenario: proceso matado en cada fase
  Dado una Ejecución de 200 ficheros
  Cuando se mata el proceso en cada una de las seis fases y WorkManager lo relanza
  Entonces la Ejecución termina completed sin Versiones duplicadas

Escenario: reanudación rápida tras la muerte del proceso
  Dado una subida en curso
  Cuando se mata el proceso con am kill
  Entonces el tramo relanzado toma la concesión al momento y el primer PATCH llega en menos de 1 min

Escenario: Doze
  Dado una copia en tramos y el emulador en Doze forzado
  Cuando sale de Doze
  Entonces la copia continúa donde estaba

Escenario: error, corte entre recibir y guardar el refresh
  Dado el punto de inyección que mata el proceso tras recibir R2
  Cuando la app arranca fuera de la gracia
  Entonces el estado es RelinkRequired, hay notificación y ninguna petición en bucle a /connect/token

Escenario: dos trabajos
  Dado un RunWorker en marcha
  Cuando se lanza un UIDT de «Copiar ahora»
  Entonces solo hay una Ejecución abierta en el servidor

Escenario: permiso denegado tras forzar la detención
  Dado am force-stop de la app
  Cuando pasa el intervalo de la pauta sin abrir la app
  Entonces no hay Ejecuciones; al abrirla, el tick vuelve a estar programado y la pauta sigue

Escenario: base corrupta
  Dado state.db corrompida con la app parada
  Cuando arranca
  Entonces se rehace sin línea base y la siguiente Ejecución no borra nada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E (emulador) | Los escenarios anteriores |

## Notas de diseño
- El punto de inyección de fallos solo existe en la compilación de depuración (un `BuildConfig` que la de publicación no tiene).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

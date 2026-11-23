---
id: 0382
titulo: Disparar el export del PC al conectar, programado o a mano y añadir las órdenes export del CLI
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0019, ADR-0031]
depende_de: [0203, 0381]
estado: pendiente
---

## Contexto
Disparo por disco (ADR-0019) aplicado por el agente, como la pauta de los Jobs. Ver [agente-pc.md §20.4](../../docs/modules/agente-pc.md#204-disparos-y-cli).

## Alcance
- Al conectar (marcador `Valid`, `OnConnectMinInterval`), programado (cron y zona del Destino, una Ejecución por ventanas pendientes en cuanto el disco esté conectado) y manual (`runRequested` del servidor).
- Órdenes `devicecloud-agent export list` y `devicecloud-agent export run <nombre> [--wait]` con la cola de órdenes de §8.2 de agente-pc.md; código de salida 7 si el disco no está conectado.
- `status` muestra los Destinos y su último resultado.

## Fuera de alcance
- Configurar Destinos (solo la PWA).

## Criterios de aceptación
```gherkin
Escenario: al conectar
  Dado un Destino "al conectar" del portátil
  Cuando se conecta su disco
  Entonces en menos de 60 s empieza una Ejecución con Trigger on_connect

Escenario: programado con el disco desconectado
  Dado un Destino programado a diario y el disco desconectado tres días
  Cuando se conecta
  Entonces se lanza una sola Ejecución

Escenario: CLI
  Cuando el usuario ejecuta "devicecloud-agent export run Disco azul --wait"
  Entonces se lanza una Ejecución manual y el CLI muestra el progreso hasta el final

Escenario: permiso denegado, configurar desde el CLI
  Cuando el usuario intenta cambiar el alcance desde el CLI
  Entonces no existe la orden y el CLI sale con 1

Escenario: error, disco no conectado
  Cuando se pide export run de un Destino cuyo disco no está
  Entonces el CLI sale con 7 y un mensaje claro
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Disparos con reloj falso y volúmenes simulados |
| Integración | Órdenes del CLI con el proceso en segundo plano |

## Notas de diseño
- Código de salida 7: **decisión del agente**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

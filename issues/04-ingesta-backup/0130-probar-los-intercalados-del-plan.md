---
id: 0130
titulo: Probar los intercalados de concurrencia del plan de backup
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: M
adrs: [ADR-0013, ADR-0017]
depende_de: [0114]
estado: pendiente
---

## Contexto
Los riesgos que fueron bloqueantes en E1–E3 son concurrencia, pérdida de datos y escalada de privilegios. [backup.md §6.13](../../docs/modules/backup.md#613-intercalados-de-concurrencia) razona los intercalados C1–C16. Este issue reproduce de forma explícita, con ganchos de pausa y contra el servidor completo por HTTP, los del **plan**: apertura, lotes y cierre. Los de subidas y finalización están en 0134 y los de seguridad y abuso en 0133. Las revisiones del PR #9 dividieron el issue original, que era L (N16 y R12).

## Alcance
- Ganchos de pausa (solo en el harness de tests) en los puntos de backup.md §6.3–§6.6.
- Intercalados por HTTP con `WebApplicationFactory` + PostgreSQL + FileSystem:
  - dos aperturas del mismo Job (C5);
  - lote nuevo frente al cierre (C4) y copia de un lote aceptado que llega tarde (C4 con C16, B2 y R3);
  - mismo lote dos veces a la vez (C16) y dos lotes distintos con la misma clave normalizada (N7);
  - cierre repetido tras una caída entre la reserva y `Linking` (C3).
- Propiedades comprobadas al final de cada caso: ninguna subida de un lote aceptado queda cancelada; cada entrada aceptada tiene una sola subida viva; una sola reserva por Ejecución; ninguna respuesta `500`.

## Fuera de alcance
- Subidas y finalización (0134). Seguridad y abuso (0133). Propiedades de la reserva con secuencias aleatorias (0129).

## Criterios de aceptación
```gherkin
Escenario: dos Ejecuciones del mismo Job en carrera (C5)
  Dado el Job "Cámara" sin Ejecución activa
  Cuando dos POST /api/backup/runs llegan a la vez
  Entonces existe una sola Ejecución activa y ambas respuestas la devuelven

Escenario: un lote duplicado que llega tarde no cancela subidas aceptadas (B2, R3)
  Dado el lote B1 aceptado con 3 entradas upload y una copia de B1 pausada antes de guardarse (gancho), y el plan cerrado entre medias con POST /api/backup/runs/{id}/plan/close
  Cuando la copia continúa
  Entonces recibe la respuesta guardada de B1 y las 3 subidas de B1 siguen vivas

Escenario: el mismo lote dos veces a la vez (C16)
  Dado el lote B4 con 3 entradas upload
  Cuando el agente lo envía dos veces en paralelo
  Entonces ambas respuestas son idénticas y cada entrada tiene una sola subida en Ingest

Escenario: error, dos lotes distintos con la misma clave (N7)
  Dado los lotes B2 con "DCIM/a.jpg" y B3 con "DCIM/A.JPG" que clasifican a la vez
  Cuando ambos se guardan
  Entonces uno acepta su entrada y el otro recibe name_conflict para ella; ninguna respuesta es 500 y solo se cancela la subida de la entrada rechazada

Escenario: cierre repetido tras una caída (C3)
  Dado un cierre que reservó la cuota y cayó antes de pasar a Linking (gancho)
  Cuando el agente repite el cierre
  Entonces existe una sola reserva para la Ejecución y la Ejecución pasa a Linking

Escenario: permiso denegado, lote enviado a la Ejecución de otro Dispositivo durante el cierre
  Dado una Ejecución del "PC" de "lucia" cerrándose
  Cuando el "Móvil" envía a la vez un lote a ella
  Entonces responde 404 run_not_found y el cierre del "PC" no se ve afectado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Intercalados explícitos del plan por HTTP (`tests/Integration`) |

## Notas de diseño
- Un intercalado que falle no se cierra «ajustando el test»: se corrige el issue que lo implementa y se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

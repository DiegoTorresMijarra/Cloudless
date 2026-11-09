---
id: 0199
titulo: Subir los ficheros con tus, replanificar tras hash_mismatch y completar la Ejecución
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0013, ADR-0031]
depende_de: [0145, 0190, 0198]
estado: pendiente
---

## Contexto
Tras el cierre del plan, el agente sube las entradas `upload` con tus (como mucho 4 a la vez), aplica el límite de ancho de banda del Dispositivo y pausa si dejan de cumplirse las condiciones de la pauta; un fichero que cambia durante la lectura se trata como el `hash_mismatch` de E4. Ver [agente-pc.md §4.8, §5 y §6](../../docs/modules/agente-pc.md#48-plan-cierre-y-subidas).

## Alcance
- Fase `Uploading` de `RunCoordinator`: lista de subidas (respuestas de los lotes y `GET …/uploads` tras `convertedToUpload`), `min(maxConcurrentUploads, 4)` en paralelo, `Location` guardada para reanudar, `IBandwidthLimiter` con el límite de la respuesta de Jobs, pausa y reanudación por condiciones cada `ConditionRecheckInterval`.
- `460`: recalcular hash y `replan`; `skipped`/`file_changing` deja la entrada para la siguiente Ejecución.
- `complete` con como mucho 1000 incidencias `client_*`; `cancel` con `failed: true` ante un fallo propio irrecuperable; `abandoned` con `max_duration` tratado como «continuar».
- Índice: `created`, `unchanged` o `superseded` → `Confirmed`; `DeletionReported` se eliminan al completar.

## Fuera de alcance
- Pauta y condiciones (0200); el `IDeviceConditions` llega por inyección.

## Criterios de aceptación
```gherkin
Escenario: subidas en paralelo con límite de ancho de banda
  Dado 10 ficheros de 8 MiB clasificados upload y un límite de 4 MiB/s
  Cuando el agente sube contra el servidor en proceso con un TimeProvider de pruebas
  Entonces nunca hay más de 4 PATCH a la vez, el envío no dura menos de 20 s simulados y las 10 entradas quedan Confirmed

Escenario: fichero que cambia durante la subida
  Dado un fichero que cambia en el disco tras calcular su hash
  Cuando termina su subida con 460 hash_mismatch
  Entonces el agente recalcula el hash, llama a replan y sube con el uploadId nuevo

Escenario: condición que deja de cumplirse
  Dado un Job con chargingOnly y el equipo enchufado al empezar
  Cuando se desenchufa a mitad de las subidas
  Entonces el agente deja de enviar PATCH en menos de ConditionRecheckInterval y continúa al volver a enchufarlo, en la misma Ejecución

Escenario: completar con incidencias
  Dado una Ejecución con un fichero bloqueado y un origen no encontrado
  Cuando se completa
  Entonces complete lleva client_file_locked y client_source_not_found y el informe es completed_with_errors

Escenario: error, la Ejecución se canceló en la PWA
  Dado que "lucia" cancela la Ejecución mientras se sube
  Cuando el agente envía el siguiente PATCH
  Entonces recibe 410 upload_gone o 409 run_not_active, cierra su LocalRun como Cancelled y no reintenta

Escenario: permiso denegado al escribir un fichero protegido
  Dado un File existente con una ACE deny write (D5) en el destino
  Cuando termina su subida
  Entonces la entrada acaba denied, el índice no cambia y el resto sigue
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Concurrencia, pausa, `replan` (hasta `skipped`), fallo propio → `cancel`, con fakes |
| Integración | Contra el servidor en proceso: subidas reales, `460` provocado modificando el fichero, cancelación desde la API de la PWA |

## Notas de diseño
- Trozos de `min(maxPatchBytes, 32 MiB, límite de ancho de banda × 60 s)`, como mínimo 256 KiB (propuesta local): con un límite, un `PATCH` no tarda más de unos 60 s (revisión del PR #14, N14).
- El límite de ancho de banda lo aplica solo el agente, para no saturar la conexión de casa (decisión del agente, D4).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

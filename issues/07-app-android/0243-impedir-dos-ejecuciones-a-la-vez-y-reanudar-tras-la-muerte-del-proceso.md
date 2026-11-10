---
id: 0243
titulo: Coordinar los trabajos con la concesión única y reanudar tras la muerte del proceso
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0232, 0242]
estado: pendiente
---

## Contexto
Un trabajo de la pauta y un UIDT de «copiar ahora» pueden coincidir, y Android puede matar el proceso en cualquier momento. Reglas de [app-android.md §7.6 y §12](../../docs/modules/app-android.md#76-una-sola-ejecución-a-la-vez). En la revisión del PR #16 (B4) la concesión (`RunGate`: `RunLease` y `Mutex`) se adelantó a 0232; aquí queda su uso por los trabajos y la reanudación.

## Alcance
- Uso de `RunGate` (0232) por `RunWorker`, el UIDT y el servicio en primer plano: quien no obtiene la concesión termina sin trabajo (`Result.success()`); un «copiar ahora» rechazado queda en `PendingUserRun` y lo ejecuta el dueño al terminar su Ejecución. Tras la muerte del proceso, la concesión del arranque anterior queda libre al momento (N5).
- Solo el dueño de la concesión refresca en segundo plano; el tick y el puente usan el mismo `Mutex` de refresco (0229).
- Reanudación tras la muerte del proceso en cada fase con lo guardado (`LocalRun*`, `batchId`, `Location` de tus): escaneo repetido, lotes reenviados, cierre repetido, `HEAD`, `GET /api/uploads/{uploadId}`, `complete` repetido.
- Ejecución cerrada en el servidor mientras tanto (`409 run_not_active`, `410`) o revinculación: se descarta la `LocalRun` y la siguiente pauta abre otra.

## Fuera de alcance
- Las pruebas de fallos de extremo a extremo (0255).

## Criterios de aceptación
```gherkin
Escenario: dos trabajos a la vez
  Dado un RunWorker en marcha
  Cuando el usuario pulsa «Copiar ahora»
  Entonces el UIDT no abre otra Ejecución, la orden queda anotada y el dueño ejecuta ese Job al terminar

Escenario: concesión de un proceso muerto
  Dado una RunLease de un arranque anterior del proceso, renovada hace 20 s
  Cuando WorkManager relanza el tramo en el arranque nuevo
  Entonces la toma al momento y continúa la Ejecución local

Escenario: error, proceso matado durante una subida
  Dado una subida al 40 % y el proceso matado
  Cuando WorkManager relanza el trabajo
  Entonces el motor hace HEAD, continúa desde el offset confirmado y la Ejecución termina sin duplicados

Escenario: proceso matado tras el último PATCH sin respuesta
  Dado el último PATCH enviado y el proceso matado antes de la respuesta
  Cuando el motor reanuda
  Entonces consulta GET /api/uploads/{uploadId} y, si hace falta, finaliza

Escenario: permiso denegado, Ejecución cancelada desde la PWA
  Dado la Ejecución cancelada por el propietario en la PWA mientras el proceso estaba muerto
  Cuando el motor reanuda y recibe 409 run_not_active
  Entonces descarta la LocalRun y espera a la siguiente pauta

Escenario: nunca dos refrescos
  Dado el tick y un tramo que necesitan un access token a la vez con el token caducado
  Cuando los dos lo piden
  Entonces solo se canjea el refresh una vez
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Robolectric) | Trabajos con `RunGate`: rechazo y orden anotada ejecutada después, concesión de otro arranque, `Mutex` de refresco compartido |
| Integración (emulador) | Muerte del proceso en cada fase (`am kill`) y reanudación contra el servidor en contenedor |

## Notas de diseño
- El motor corre en el proceso principal (solo `AuthActivity` tiene un proceso propio, ADR-0034, y no usa el motor); la concesión en SQLite cubre además los trabajos relanzados tras una muerte.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

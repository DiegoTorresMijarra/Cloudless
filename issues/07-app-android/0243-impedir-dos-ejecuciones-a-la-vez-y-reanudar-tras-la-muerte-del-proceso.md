---
id: 0243
titulo: Impedir dos Ejecuciones a la vez y reanudar tras la muerte del proceso
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0242]
estado: pendiente
---

## Contexto
Un trabajo de la pauta y un UIDT de «copiar ahora» pueden coincidir, y Android puede matar el proceso en cualquier momento. Reglas de [app-android.md §7.6 y §12](../../docs/modules/app-android.md#76-una-sola-ejecución-a-la-vez).

## Alcance
- Concesión `RunLease` (fila única en SQLite tomada con `BEGIN IMMEDIATE`) más un `Mutex` del proceso; renovación cada 30 s y caducidad a los 90 s (**propuesta local**). Quien no la obtiene termina sin trabajo (`Result.success()`); un «copiar ahora» rechazado queda anotado y lo ejecuta el dueño a continuación.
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

Escenario: concesión huérfana
  Dado una RunLease sin renovar desde hace 2 min (proceso muerto)
  Cuando arranca un tramo
  Entonces la toma y continúa la Ejecución local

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
| Unidad (JVM y Robolectric) | Concesión (toma, renovación, caducidad, rechazo), orden anotada, `Mutex` de refresco |
| Integración (emulador) | Muerte del proceso en cada fase (`am kill`) y reanudación contra el servidor en contenedor |

## Notas de diseño
- La app corre en un solo proceso (sin `android:process`); la concesión en SQLite cubre además los trabajos relanzados tras una muerte.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

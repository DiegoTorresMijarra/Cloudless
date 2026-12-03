---
id: 0422
titulo: Parar limpio ante credenciales rechazadas, límites del proveedor, caídas y pérdida del arrendamiento, y reanudar
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0015]
depende_de: [0408, 0421]
estado: pendiente
---

## Contexto
Idempotencia, reintentos y límites del proveedor; la sesión exclusiva con un bloqueo en la base de datos. Ver [replication-s3.md §14](../../docs/modules/replication-s3.md#14-fallos-reintentos-reanudación-y-costes).

## Alcance
- Corte por `ThrottleGiveUpAfter` (30 min de espera acumulada) → `Interrupted(provider_throttled)`; intentos agotados → `Interrupted(provider_unavailable)`.
- Credenciales rechazadas → `Failed(credentials_rejected)`, `CredentialsRejectedSince`, `ReplicaCredentialsRejected` una vez por episodio; las automáticas como mucho una vez al día durante el episodio; se cierra con una Ejecución correcta o al cambiar las credenciales.
- `container_not_found`, `clock_skew` y `key_mismatch` (descifrado de `keycheck` al abrir la sesión una vez por día) → `Failed`.
- **Secretos ilegibles** (revisión del PR #23): `IReplicaSecretStore` devuelve `Missing` o `Unreadable` → `Failed(secrets_unreadable)`, Destino `Disabled(secrets_unreadable)` y evento `ReplicaTargetDisabled` (aviso `Critical`, 0433); solo sale reconectando (0426). Lo mismo con `remote_taken_over` (evento con ese motivo).
- Pérdida del arrendamiento: dejar de escribir y `Interrupted(lease_lost)`.
- `AbandonExportRuns` de E10 para las Ejecuciones de réplica sin latido; arrendamiento caducado a los 10 min.
- `MaxRunDuration` (72 h).
- Lo subido y registrado `Live` no se repite; las subidas multiparte se reanudan (0408).

## Fuera de alcance
- Avisos (0433).

## Criterios de aceptación
```gherkin
Escenario: anillo de Data Protection cambiado
  Dado un Destino cuyos secretos ya no se pueden descifrar
  Cuando se abre una sesión
  Entonces Failed(secrets_unreadable), el Destino queda Disabled(secrets_unreadable) y se publica ReplicaTargetDisabled

Escenario: proveedor que limita
  Dado un proveedor que responde 429 durante 40 minutos
  Cuando se ejecuta un vínculo
  Entonces termina Interrupted(provider_throttled) a los 30 minutos de espera y la siguiente sigue donde se quedó

Escenario: credenciales rechazadas
  Dado credenciales revocadas en el proveedor
  Cuando se ejecuta un vínculo
  Entonces Failed(credentials_rejected), CredentialsRejectedSince y un solo ReplicaCredentialsRejected

Escenario: arrendamiento perdido
  Dado una Ejecución cuyo latido no se renueva a tiempo y otra toma el arrendamiento
  Cuando la primera intenta seguir
  Entonces deja de escribir y termina Interrupted(lease_lost) sin confirmar

Escenario: caída del servidor
  Dado el servidor reiniciado a mitad de una Ejecución
  Cuando pasa AbandonExportRuns
  Entonces la Ejecución queda Interrupted(server_restarted) y la siguiente no repite lo registrado

Escenario: clave que no corresponde
  Dado un keycheck remoto cifrado con otra clave
  Cuando se abre la sesión
  Entonces Failed(key_mismatch) y no se sube nada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Manejador HTTP con fallos inyectados, reloj falso, dos procesos con el mismo Destino |

## Notas de diseño
- Las Ejecuciones de reconciliación y de borrado remoto siguen las mismas reglas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

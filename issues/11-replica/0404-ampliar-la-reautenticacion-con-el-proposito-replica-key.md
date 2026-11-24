---
id: 0404
titulo: Ampliar la reautenticación con el propósito replica_key
epica: E11 Réplica
tipo: feature
tamaño: S
adrs: [ADR-0037, ADR-0043, ADR-0025]
depende_de: [0358]
estado: pendiente
---

## Contexto
ADR-0043 (punto 8) exige reautenticación para crear Destinos de réplica, ver el kit, regenerar la clave, cambiar la conexión o las credenciales, reconectar y borrar lo remoto. Ver [identity.md §18.1](../../docs/modules/identity.md#181-reautenticación-para-la-clave-y-la-conexión-de-la-réplica).

## Alcance
- Propósito `replica_key` en `POST /api/auth/reauthenticate` con `targetId` (Destino o `draftId` del alta, un UUID que genera la PWA).
- Mismas reglas que `export_dump` (0358): solo Sesión `Pwa` con `Authorization: Bearer`, contraseña con Argon2id y bloqueo de E1, límite de peticiones, prueba de 5 minutos y un solo uso ligada a la Sesión, al propósito y al objetivo.
- `IReauthenticationVerifier.ConsumeAsync(principal, "replica_key", targetId, proof)`.

## Fuera de alcance
- Qué casos de uso la piden (0405, 0412, 0413, 0425, 0426 y 0427).

## Criterios de aceptación
```gherkin
Escenario: prueba válida
  Dado el superadmin en su Sesión Pwa
  Cuando se reautentica con purpose replica_key y el targetId de un Destino
  Entonces recibe una prueba dc_rp_ que se consume una vez para ese Destino

Escenario: otro propósito
  Dada una prueba export_dump para el Destino
  Cuando se presenta como replica_key
  Entonces se rechaza con reauthentication_invalid y no se consume

Escenario: otra Sesión
  Dada una prueba replica_key emitida en otra Sesión
  Cuando se presenta
  Entonces se rechaza con reauthentication_invalid

Escenario: prueba caducada
  Dada una prueba replica_key emitida hace más de 5 minutos
  Cuando se presenta
  Entonces se rechaza con reauthentication_invalid (motivo expired) y no se ejecuta la operación

Escenario: prueba ya consumida
  Dada una prueba replica_key ya usada una vez
  Cuando se presenta otra vez
  Entonces se rechaza con reauthentication_invalid (motivo consumed)

Escenario: permiso denegado, Token
  Cuando un Token pide POST /api/auth/reauthenticate con replica_key
  Entonces 403 interactive_session_required

Escenario: contraseña errónea
  Cuando se envía una contraseña incorrecta cinco veces
  Entonces la cuenta queda bloqueada como en E1
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Emisión, consumo, caducidad, objetivo y Sesión con PostgreSQL |

## Notas de diseño
- Test de catálogo: la lista de propósitos admitidos es `approval`, `export_dump` y `replica_key`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

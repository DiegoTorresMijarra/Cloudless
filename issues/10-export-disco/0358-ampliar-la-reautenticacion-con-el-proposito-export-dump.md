---
id: 0358
titulo: Ampliar la reautenticación de Identity con el propósito export_dump
epica: E10 Export a disco externo
tipo: feature
tamaño: S
adrs: [ADR-0042, ADR-0037]
depende_de: [0303]
estado: pendiente
---

## Contexto
ADR-0042 (punto 6): ordenar un volcado de la base de datos exige la contraseña otra vez. Reutiliza la prueba de ADR-0037 con un propósito nuevo. Ver [identity.md §17.3](../../docs/modules/identity.md#173-reautenticación-para-el-volcado).

## Alcance
- `Purpose` admite `approval` y `export_dump` (lista cerrada); otro → `400 invalid_purpose`.
- `POST /api/auth/reauthenticate` y `IReauthenticationVerifier.ConsumeAsync` sin otros cambios (mismas reglas de Sesión, bloqueo, límite, caducidad y un solo uso).
- Auditoría con el propósito en `Details`.

## Fuera de alcance
- Quién la exige (0361, 0389).

## Criterios de aceptación
```gherkin
Escenario: prueba para un volcado
  Dado el superadmin en su Sesión Pwa
  Cuando pide una prueba con purpose export_dump y el targetId de un Destino
  Entonces recibe dc_rp_… válida 5 minutos para ese Destino

Escenario: prueba de otro propósito
  Dada una prueba emitida con purpose approval
  Cuando se consume con purpose export_dump
  Entonces Invalid(other_target) y no se gasta

Escenario: permiso denegado, Sesión Device
  Cuando una Sesión Device pide una prueba
  Entonces 403 interactive_session_required

Escenario: error, propósito desconocido
  Cuando se pide con purpose "foo"
  Entonces 400 invalid_purpose y no cuenta para el bloqueo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de propósitos y consumo cruzado |
| Integración | Endpoint con Sesiones `Pwa`, `Device` y Tokens |

## Notas de diseño
- Para registrar un Destino nuevo, `targetId` es el `candidateId`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

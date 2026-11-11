---
id: 0293
titulo: Pedir el alcance de carpetas y acciones en la pantalla de consentimiento
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0027, ADR-0024]
depende_de: [0038, 0155, 0260]
estado: pendiente
---

## Contexto
Decisión del usuario (Q25): el usuario elige en el consentimiento las carpetas y las acciones que concede, como al emitir un Token de IA. La pantalla tiene que identificar sin ambigüedad al cliente (consentimiento engañoso). Amplía `/consent` de 0038. Ver [pwa.md §16.3](../../docs/modules/pwa.md#163-consentimiento).

## Alcance
- `/consent` con los datos de `GET /api/auth/consent/{requestId}`: cliente (nombre saneado y truncado, `client_id`, dominio de la `redirect_uri`, quién lo registró y cuándo), selector de carpetas (de 0155, limitado a las que tienen `token.issue`), casillas de acciones agrupadas en lenguaje claro y el aviso fijo de lo que nunca podrá hacer sin aprobación aparte.
- Con concesión vigente, parte de su alcance; «Aprobar» deshabilitado sin carpeta y acción.
- Errores del servidor marcados en su campo.

## Fuera de alcance
- Lógica del servidor (0260).

## Criterios de aceptación
```gherkin
Escenario: consentir con alcance
  Dado "ana" llega a /consent desde "cli-ia"
  Cuando elige la carpeta "Casa/Fotos" y «Ver y descargar» y pulsa «Aprobar»
  Entonces la PWA envía scopeNodeIds y scopeActions y vuelve al cliente con un código

Escenario: identificación del cliente
  Dado "cli-ia" con displayName "Asistente oficial de Device Cloud" y redirect https://ia.example.org/cb
  Cuando se muestra el consentimiento
  Entonces se ven también el client_id, «ia.example.org» y «Registrado por root el 1 de noviembre de 2026»

Escenario: nombre malicioso
  Dado un cliente con displayName de 300 caracteres con HTML y U+202E
  Cuando se muestra
  Entonces aparece como texto, sin U+202E y recortado a 64 grafemas

Escenario: exigir aprobación fuera de banda
  Cuando "ana" marca «Exigir que apruebe en Device Cloud las acciones destructivas» y aprueba
  Entonces la PWA envía requireOutOfBandApproval true; la casilla aparece desmarcada por defecto

Escenario: sin alcance
  Cuando no elige ninguna carpeta
  Entonces «Aprobar» está deshabilitado

Escenario: carpeta sin token.issue
  Cuando el selector se abre
  Entonces no ofrece las carpetas sin token.issue; y si el servidor responde node_action_denied, la carpeta se marca con el motivo

Escenario: aviso fijo
  Cuando se muestra el consentimiento
  Entonces aparece «Este cliente no podrá compartir, administrar, emitir Tokens, gestionar usuarios ni Jobs sin que lo apruebes aparte en la PWA»

Escenario: denegar
  Cuando pulsa «Denegar»
  Entonces el cliente recibe access_denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Formulario, agrupación de acciones, saneado del nombre (casos compartidos con 0268) |
| E2E (Playwright + axe) | Flujo con un cliente OAuth de prueba (0297) |

## Notas de diseño
- Las acciones sensibles no aparecen como casillas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

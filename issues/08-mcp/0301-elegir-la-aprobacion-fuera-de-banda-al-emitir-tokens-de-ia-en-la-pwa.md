---
id: 0301
titulo: Elegir la aprobación fuera de banda al emitir Tokens de IA en la PWA
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0036, ADR-0035, ADR-0027]
depende_de: [0037, 0259]
estado: pendiente
---

## Contexto
Decisión del usuario U3 (2026-11-11, revisión del PR #18): cada Token o concesión tiene la opción «exigir aprobación fuera de banda», que fuerza la aprobación en la PWA en vez de MRTR, para agentes desatendidos; está **activada por defecto en los Tokens de IA**. Con U1, un Token de IA solo vale en `/mcp` y una API key solo en la API REST, y la pantalla tiene que explicarlo. Amplía la pantalla de Tokens de 0037. Ver [identity.md §15.4](../../docs/modules/identity.md#154-principal-de-una-credencial-de-ia) y [mcp.md §5.2](../../docs/modules/mcp.md#52-capa-1-mrtr).

## Alcance
- Formulario de emisión: con tipo «Token de IA», casilla «Exigir aprobación fuera de banda (recomendado para agentes que funcionan solos)», **marcada por defecto**; con tipo «API key», la casilla no aparece.
- Texto de ayuda: «Un Token de IA solo sirve para conectar un cliente MCP; una API key solo sirve para la API REST».
- Lista de Tokens: columna o etiqueta «Aprobación fuera de banda» y acción para cambiarla (`PATCH /api/tokens/{id}`), con confirmación al **desactivarla** («Las acciones destructivas podrán confirmarse dentro del cliente de IA, sin pasar por Device Cloud»).

## Fuera de alcance
- El modelo y la API (0259). La opción en las concesiones (0293, 0294).

## Criterios de aceptación
```gherkin
Escenario: emitir un Token de IA con el valor por defecto
  Dado "ana" en la pantalla de Tokens
  Cuando emite un Token de tipo «Token de IA» sin tocar la casilla
  Entonces la PWA envía requireOutOfBandApproval true y el Token aparece con la etiqueta «Aprobación fuera de banda»

Escenario: desactivar la opción
  Dado ese Token
  Cuando "ana" desactiva la opción
  Entonces la PWA pide confirmación con el aviso, envía PATCH con requireOutOfBandApproval false y quita la etiqueta

Escenario: API key
  Cuando "ana" elige el tipo «API key»
  Entonces la casilla no aparece y la ayuda dice que una API key solo sirve para la API REST

Escenario: permiso denegado: Token ajeno
  Dado que la API responde 404 token_not_found al cambiar la opción (Token revocado o ajeno)
  Cuando "ana" guarda
  Entonces la PWA muestra «Este Token ya no existe» y recarga la lista
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Formulario: valor por defecto según el tipo, confirmación al desactivar |
| E2E (Playwright + axe) | Emisión y cambio de la opción en tema claro y oscuro |

## Notas de diseño
- Se creó en la revisión del PR #18 con un número mayor; 0297 no lo cubre y este issue trae su propio E2E.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

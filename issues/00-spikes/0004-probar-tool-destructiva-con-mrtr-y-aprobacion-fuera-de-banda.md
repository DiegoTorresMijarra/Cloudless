---
id: 0004
titulo: Probar una tool destructiva con MRTR y aprobación fuera de banda con dos clientes MCP reales
epica: Spikes previos (S2 MCP)
tipo: spike
tamaño: M
adrs: [ADR-0009, ADR-0008]
depende_de: [0003]
estado: pendiente
---

## Contexto
ADR-0009 prevé confirmación humana en dos capas: MRTR (`input_required`) y solicitud de aprobación persistente. Hay que comprobar el soporte real de MRTR en clientes y que el token de confirmación (firmado, de un solo uso, ligado al hash de parámetros) funciona fuera de banda. La parte de servidor se ejecuta en la nube; la prueba con los dos clientes reales la ejecuta el usuario en local.

## Alcance
- Ampliar `spikes/s2-mcp/` con una tool destructiva `delete_node` (sobre datos falsos) con `destructiveHint`.
- Capa 1: MRTR con `input_required`; registrar qué clientes lo soportan.
- Capa 2: solicitud de aprobación persistente (tabla en memoria o SQLite del spike) aprobable por un endpoint "PWA simulada"; token de confirmación firmado, un solo uso, ligado al hash de parámetros, con caducidad.
- Escape y truncado de nombres de fichero en el texto de confirmación (prueba con nombres con instrucciones tipo prompt injection).
- Guía `spikes/s2-mcp/README.md` para que el usuario pruebe con 2 clientes MCP reales (propuesta por defecto: Claude Desktop/Claude Code y otro cliente a elegir por el usuario) y rellene la tabla de resultados.

## Fuera de alcance
- Módulo Approvals real (E8), notificaciones (E9).

## Criterios de aceptación
```gherkin
Escenario: cliente con MRTR confirma una operación destructiva
  Dado un cliente que soporta MRTR y un token con scope de borrado
  Cuando invoca delete_node
  Entonces el servidor responde input_required, el humano confirma en el cliente y el nodo falso se borra una sola vez

Escenario: cliente sin MRTR usa la aprobación fuera de banda
  Dado un cliente sin soporte de MRTR
  Cuando invoca delete_node
  Entonces se crea una solicitud de aprobación pendiente, la tool devuelve su identificador, y tras aprobarla fuera de banda la repetición de la llamada con el token de confirmación ejecuta el borrado

Escenario: token de confirmación reutilizado o con parámetros distintos
  Dado un token de confirmación ya usado, caducado o emitido para otros parámetros
  Cuando se reintenta delete_node
  Entonces se rechaza y no se borra nada

Escenario: token sin scope de borrado
  Dado un token sin el scope de borrado
  Cuando invoca delete_node
  Entonces se rechaza antes de crear ninguna solicitud de aprobación

Escenario: spike fallido o inconcluyente
  Dado que ningún cliente real soporta MRTR o la aprobación fuera de banda no es viable con el SDK
  Cuando se redacta la conclusión
  Entonces se documenta qué cliente/versión se probó y se añade una pregunta abierta en 04-handoff, sin modificar ADR-0009
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Flujo MRTR y aprobación con cliente del SDK (feliz, token reutilizado, parámetros distintos, sin scope) |
| Manual | Dos clientes MCP reales, tabla en `docs/research/06-spike-s2-mcp.md` |

## Notas de diseño
- El token de confirmación usa HMAC con clave del spike; la clave real se gestionará con `ISecretStore` más adelante.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

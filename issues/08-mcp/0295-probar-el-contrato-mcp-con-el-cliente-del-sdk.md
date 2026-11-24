---
id: 0295
titulo: Probar el contrato MCP con el cliente del SDK contra el servidor en contenedor
epica: E8 MCP
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0009, ADR-0035, ADR-0036]
depende_de: [0012, 0276, 0277, 0278, 0282, 0285, 0286, 0291]
estado: pendiente
---

## Contexto
ADR-0017 y ADR-0009: la especificación MCP cambia rápido, así que hay tests de contrato con el cliente MCP del SDK contra el servidor en contenedor que cubren tools, autorización por alcance, MRTR y aprobaciones. Ver [mcp.md §12](../../docs/modules/mcp.md#12-estrategia-de-tests-adr-0017).

## Alcance
- Suite en `tests/Contracts/Mcp` con Testcontainers (imagen del servidor de 0012, PostgreSQL, almacén FileSystem) y el cliente del SDK fijado en S2.
- Datos de prueba: usuarios, Espacios, ACEs, un Dispositivo con Jobs y Ejecuciones (agente simulado de 0131), un cliente OAuth de prueba que completa el flujo con PKCE y `resource`.
- Casos: descubrimiento desde el `401`; `tools/list` (instantánea con anotaciones); cada tool con Token y con Sesión `OAuthClient`; alcance y `404`/`403`; MRTR completo y rechazo de `requestState` reutilizado; aprobación de extremo a extremo (pedir, aprobar por la API como el dueño, `get_approval`); `approval_required` para las sensibles.
- Se ejecuta en la etapa de integración de la CI.

## Fuera de alcance
- Seguridad específica (0296), pantallas (0297), clientes reales (0299).

## Criterios de aceptación
```gherkin
Escenario: descubrimiento
  Dado el servidor en contenedor y el cliente del SDK sin token
  Cuando conecta a /mcp
  Entonces recibe 401 con resource_metadata, obtiene los metadatos y el servidor de autorización, y completa el flujo con el cliente OAuth de prueba

Escenario: catálogo estable
  Cuando el cliente pide tools/list
  Entonces recibe exactamente las 29 tools de mcp.md §4 y el resultado coincide con la instantánea versionada en tests/Contracts (nombres, esquemas y anotaciones); cambiar una anotación, un argumento o una tool rompe la prueba hasta que se actualiza la instantánea a propósito (las tools de E10 y E11 la amplían cuando se registran)

Escenario: misma tabla para Token y OAuth
  Dado un Token de IA y una Sesión OAuthClient de "ana" con el mismo alcance
  Cuando cada uno llama a list_children, read_text y create_folder sobre los mismos Nodos
  Entonces los resultados (y los códigos de error) son iguales

Escenario: MRTR de extremo a extremo
  Cuando el cliente llama a delete_node, responde confirm true y reenvía
  Entonces el Nodo va a la papelera y reenviar el mismo requestState devuelve confirmation_invalid

Escenario: aprobación de extremo a extremo
  Dado un cliente sin MRTR
  Cuando llama a delete_node, el test aprueba la solicitud como "ana" por la API y el cliente llama a get_approval
  Entonces get_approval devuelve succeeded y el Nodo está en la papelera

Escenario: argumentos inválidos
  Cuando el cliente llama a get_node con nodeId "x" o a manage_user con operation "change_role"
  Entonces recibe isError true con code invalid_arguments (no un error JSON-RPC -32602), y la instantánea del catálogo recoge ese contrato

Escenario: sensibles siempre por aprobación
  Cuando el cliente llama a cada tool ApprovalOnly con argumentos válidos
  Entonces todas devuelven approval_required y nada cambia hasta aprobar
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato MCP | Lo anterior, en la CI |

## Notas de diseño
- Necesita la ejecución de 0300 (excepción de orden, ver 0272). Los casos MRTR usan un Token con `requireOutOfBandApproval = false`; uno con el valor por defecto comprueba que va siempre por aprobación (U3). `move_node` lo cubre 0302, que añade sus casos a esta suite.
- Si el cliente del SDK fijado en S2 no admite MRTR, el caso MRTR usa un cliente HTTP mínimo que construye las peticiones JSON-RPC a mano **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

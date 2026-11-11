---
id: 0037
titulo: Crear las pantallas de Dispositivos y Tokens en la PWA
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0003, ADR-0008, ADR-0017]
depende_de: [0029, 0031, 0035]
estado: pendiente
---

## Contexto
Los usuarios vinculan Dispositivos y emiten Tokens desde la PWA (ADR-0008). Los admins consultan y revocan los de los usuarios que gestionan. Ver [identity.md §10.5 y §10.6](../../docs/modules/identity.md#105-dispositivos).

## Alcance
- `/devices`: listado propio, botón "Vincular dispositivo" que muestra el código `XXXX-XXXX` con cuenta atrás hasta su caducidad y la URL del servidor a introducir; renombrar y revocar con confirmación; estado `relink_required` tras una reutilización con botón "Revincular", que pide un código de revinculación para ese Dispositivo (`POST /api/devices/link-codes` con `{deviceId}`, 0029) y lo muestra igual que el de vinculación; el Dispositivo revinculado sigue siendo el mismo en la lista ([Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Junto a "Revincular", aviso fijo: «Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo», porque un código de revinculación da acceso a todo su `DeviceRoot` y la `reuse_detected` que lo dejó en `relink_required` puede ser señal de robo ([Q65](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). Al pulsar "Vincular dispositivo" con algún Dispositivo en `relink_required`, aviso de que, si es el mismo equipo, debe usarse "Revincular" para no dejar el antiguo abandonado.
- `/tokens`: listado propio; formulario de emisión (nombre, tipo, acciones del catálogo sin `share`, `admin` ni `token.issue`, identificadores de Nodo, caducidad obligatoria con máximo); diálogo que muestra el token **una sola vez** con botón de copiar; revocación con confirmación.
- Vista de administración de Dispositivos y Tokens de un usuario (desde el detalle de 0036) para `superadmin` y `admin`.

## Fuera de alcance
- Selector de Nodos en el árbol (E5, cuando exista el explorador; en E1 se introducen identificadores). Cliente de vinculación en los agentes (E6, E7). Acción «Este equipo no llegó a conectarse», que fuerza `RelinkRequired` ([Q69](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: issue 0135).

## Criterios de aceptación
```gherkin
Escenario: generar un código de vinculación
  Dado "diego" en /devices
  Cuando pulsa "Vincular dispositivo"
  Entonces ve un código XXXX-XXXX con su caducidad; al caducar la pantalla lo indica y ofrece generar otro

Escenario: el Dispositivo aparece tras vincularse
  Dado un código mostrado en la PWA
  Cuando un cliente de prueba lo canjea por HTTP
  Entonces la lista muestra el nuevo Dispositivo al refrescar

Escenario: revincular un Dispositivo en relink_required (Q34)
  Dado "diego" en /devices con el Dispositivo "Portátil" en relink_required (fixture)
  Cuando pulsa "Revincular" en "Portátil" y un cliente de prueba canjea por HTTP el código mostrado
  Entonces al refrescar la lista sigue habiendo un único "Portátil", ahora activo, y no aparece ningún Dispositivo nuevo

Escenario: aviso de posible robo junto a Revincular (Q65)
  Dado "diego" en /devices con el Dispositivo "Portátil" en relink_required
  Cuando ve la fila de "Portátil"
  Entonces junto a "Revincular" aparece el aviso «Si sospechas un robo, revoca el Dispositivo en lugar de revincularlo» y el botón de revocar está disponible

Escenario: Revincular no se ofrece fuera de relink_required
  Dado "diego" con un Dispositivo activo y otro revocado
  Cuando abre /devices
  Entonces ninguno de los dos muestra "Revincular"; si el servidor responde 409 device_not_relink_required (p. ej. porque otra pestaña lo revocó) se muestra el error y se refresca la lista

Escenario: aviso al vincular con Dispositivos pendientes de revincular
  Dado "diego" con un Dispositivo en relink_required
  Cuando pulsa "Vincular dispositivo"
  Entonces ve el aviso que sugiere "Revincular" y puede continuar y generar un código normal

Escenario: emitir un Token
  Dado "diego" en /tokens
  Cuando emite un Token con read y caducidad a 30 días
  Entonces ve el token una sola vez; al cerrar el diálogo el listado muestra solo el prefijo

Escenario: acciones prohibidas no seleccionables
  Dado el formulario de emisión
  Cuando se despliega la lista de acciones
  Entonces share, admin y token.issue no aparecen; si el servidor responde forbidden_scope_action se muestra el error

Escenario: revocar un Token
  Dado un Token vigente
  Cuando "diego" lo revoca y confirma
  Entonces aparece como revocado

Escenario: un user no ve los Dispositivos de otros
  Dado un usuario con rol user
  Cuando navega a la vista de administración de Dispositivos de otro usuario
  Entonces se le redirige con aviso de permiso denegado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Formulario de Token (validaciones), cuenta atrás del código, botón "Revincular" según `status` |
| E2E (Playwright) | Vinculación y revinculación con cliente HTTP de prueba, emisión y revocación de Token, acceso denegado |

## Notas de diseño
- **Tecnología de UI** (decisión del usuario para E5, [ADR-0027](../../docs/adr/0027-frontal-pwa-con-tailwind-y-angular-cdk.md)): Tailwind CSS y el Angular CDK, sin librería de componentes; si [0152](../05-pwa/0152-crear-la-base-de-la-interfaz-con-tailwind-cdk-i18n-y-accesibilidad.md) ya existe, se usan sus componentes de `shared/ui`. El alcance de este issue no cambia.
- El token y el código no se guardan en almacenamiento persistente del navegador.
- **Cambio de E8** (decisiones del usuario U1 y U3, 2026-11-11, revisión del PR #18): al emitir un Token de IA, la pantalla muestra la casilla «Exigir aprobación fuera de banda», marcada por defecto, y explica que un Token de IA solo vale para conectar un cliente MCP y una API key solo para la API REST. Lo implementa [0301](../08-mcp/0301-elegir-la-aprobacion-fuera-de-banda-al-emitir-tokens-de-ia-en-la-pwa.md).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

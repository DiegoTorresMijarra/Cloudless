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
- `/devices`: listado propio, botón "Vincular dispositivo" que muestra el código `XXXX-XXXX` con cuenta atrás hasta su caducidad y la URL del servidor a introducir; renombrar y revocar con confirmación; estado `relink_required` tras una reutilización (qué ofrece la pantalla para revincular depende de [Q34](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)).
- `/tokens`: listado propio; formulario de emisión (nombre, tipo, acciones del catálogo sin `share`, `admin` ni `token.issue`, identificadores de Nodo, caducidad obligatoria con máximo); diálogo que muestra el token **una sola vez** con botón de copiar; revocación con confirmación.
- Vista de administración de Dispositivos y Tokens de un usuario (desde el detalle de 0036) para `superadmin` y `admin`.

## Fuera de alcance
- Selector de Nodos en el árbol (E5, cuando exista el explorador; en E1 se introducen identificadores). Cliente de vinculación en los agentes (E6, E7).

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
| Unitarios (Vitest) | Formulario de Token (validaciones), cuenta atrás del código |
| E2E (Playwright) | Vinculación con cliente HTTP de prueba, emisión y revocación de Token, acceso denegado |

## Notas de diseño
- El token y el código no se guardan en almacenamiento persistente del navegador.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

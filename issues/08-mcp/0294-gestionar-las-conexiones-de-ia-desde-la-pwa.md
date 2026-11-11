---
id: 0294
titulo: Gestionar las conexiones de IA desde la cuenta de la PWA
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0027]
depende_de: [0037, 0263, 0293]
estado: pendiente
---

## Contexto
El usuario revisa, cambia y revoca lo que concedió a cada cliente de IA, y encuentra cómo conectar uno. Ver [pwa.md §16.4](../../docs/modules/pwa.md#164-conexiones-de-ia).

## Alcance
- `/account/connections`: lista de concesiones con cliente, carpetas (las que ya no existen, marcadas), acciones, último uso y Sesiones activas.
- Editar con el mismo selector de 0293 (`PUT` con `If-Match`; ante `412`, recarga conservando lo elegido); revocar con confirmación.
- «Cómo conectar»: URL de `/mcp` con «Copiar» y enlace a la pantalla de Tokens (0037).

## Fuera de alcance
- Tokens de IA (siguen en 0037).

## Criterios de aceptación
```gherkin
Escenario: ver las conexiones
  Dado "ana" con una concesión a "cli-ia"
  Cuando abre /account/connections
  Entonces ve "cli-ia" con sus carpetas, acciones, último uso y 1 Sesión activa

Escenario: reducir el alcance
  Cuando quita la acción «Crear y modificar» y guarda
  Entonces la PWA envía PUT con If-Match y muestra la conexión actualizada

Escenario: editado en otra pestaña
  Cuando el servidor responde 412 grant_version_mismatch
  Entonces la PWA recarga, avisa «Otra persona cambió esta conexión; revisa los datos» y conserva lo elegido

Escenario: revocar
  Cuando pulsa «Revocar» y confirma
  Entonces la conexión desaparece y el aviso dijo que el cliente tendrá que pedir acceso de nuevo y que sus solicitudes pendientes se cancelarán

Escenario: carpeta que ya no existe
  Dado una concesión con un Nodo purgado
  Cuando abre la lista
  Entonces esa carpeta aparece como «Ya no existe»

Escenario: exigir aprobación fuera de banda
  Cuando "ana" marca «Exigir aprobación fuera de banda» en la conexión de "cli-ia" y guarda
  Entonces la PWA envía PUT con requireOutOfBandApproval true e If-Match

Escenario: permiso denegado: conexión ajena
  Dado que la API responde 404 grant_not_found al editar una conexión (p. ej. revocada en otra pestaña o de otro usuario por un enlace manipulado)
  Cuando "ana" guarda
  Entonces la PWA muestra «Esta conexión ya no existe» y la quita de la lista

Escenario: URL de conexión
  Cuando abre «Cómo conectar»
  Entonces ve "https://nube.casa/mcp" con un botón «Copiar»
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Lista, edición, `412` |
| E2E (Playwright + axe) | Ver, editar y revocar (0297) |

## Notas de diseño
- Entrada «Conexiones de IA» en la cuenta (0172), no en la administración.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

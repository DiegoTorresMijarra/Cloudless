---
id: 0297
titulo: Probar de extremo a extremo el consentimiento, la bandeja de aprobaciones y las conexiones de IA
epica: E8 MCP
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0035, ADR-0036]
depende_de: [0014, 0292, 0293, 0294, 0295]
estado: pendiente
---

## Contexto
E2E con Playwright de las pantallas de E8 con un cliente MCP de pruebas, incluido el consentimiento engañoso. Ver [pwa.md §16](../../docs/modules/pwa.md#16-ampliaciones-de-e8).

## Alcance
- Escenarios Playwright con `@axe-core/playwright` (tema claro y oscuro) sobre el servidor en contenedor (base de 0014).
- Un cliente MCP de pruebas (script con el cliente del SDK) que completa la autorización en el navegador de Playwright y llama a tools.

## Fuera de alcance
- Clientes reales (0299).

## Criterios de aceptación
```gherkin
Escenario: de la autorización a la aprobación
  Dado el cliente de pruebas registrado por el superadmin
  Cuando "ana" autoriza en /consent con la carpeta "Fotos" y «Ver y descargar» y «Enviar a la papelera», el cliente (sin MRTR) llama a delete_node y "ana" aprueba en /approvals
  Entonces la carpeta está en la papelera y el cliente ve succeeded con get_approval

Escenario: consentimiento engañoso
  Dado un cliente registrado con displayName "Device Cloud (oficial)" y redirect en "phishing.example"
  Cuando "ana" llega a /consent
  Entonces la pantalla muestra «phishing.example» y el client_id junto al nombre, y axe no informa de infracciones serious ni critical

Escenario: rechazar
  Cuando "ana" rechaza una solicitud
  Entonces el cliente ve rejected con get_approval

Escenario: revocar una conexión
  Cuando "ana" revoca la conexión del cliente
  Entonces la siguiente llamada del cliente a /mcp recibe 401

Escenario: superadmin solo mira
  Cuando el superadmin abre «Todas» y el detalle de una solicitud de "ana"
  Entonces no hay botones de decisión
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E | Lo anterior en la CI |

## Notas de diseño
- El *polling* del contador se acelera en los E2E con un ajuste de prueba del frontal.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

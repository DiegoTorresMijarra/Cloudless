---
id: 0206
titulo: Avisar de versiones nuevas del agente y de protocolo no admitido sin autoactualización
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0010]
depende_de: [0181, 0201]
estado: pendiente
---

## Contexto
Decisión del usuario: como el APK de ADR-0010, el agente avisa en `status`, en el log y en la PWA si hay versión nueva o si el protocolo deja de ser compatible (`426`); la instalación la hace el usuario. Ver [agente-pc.md §10](../../docs/modules/agente-pc.md#10-actualización-y-compatibilidad).

## Alcance
- Consulta de `GET /api/agent-releases` al arrancar y cada `UpdateCheckInterval`; comparación SemVer con su versión para su sistema y arquitectura; `StatusNote` y una línea de log al día.
- `426` en cualquier petición: deja de sincronizar (sin Ejecuciones ni subidas), `StatusNote` de error con `minimum` y `current`, sigue consultando solo el catálogo; código de salida 5 en el CLI.
- El agente nunca descarga ni ejecuta instaladores.

## Fuera de alcance
- Lado servidor (0180, 0181). Pantalla (0210).

## Criterios de aceptación
```gherkin
Escenario: hay versión nueva
  Dado el agente 1.4.2 y un catálogo con 1.5.0 para su plataforma
  Cuando hace la consulta de versiones
  Entonces status muestra "Hay una versión nueva (1.5.0)" y el log lo dice una vez ese día

Escenario: sin versión nueva
  Dado el catálogo con 1.4.2
  Cuando consulta
  Entonces no hay aviso

Escenario: error, protocolo no admitido
  Dado un servidor que responde 426 con minimum 2
  Cuando el agente consulta los Jobs
  Entonces no abre Ejecuciones, status muestra el error con la versión mínima y run-now sale con 5

Escenario: permiso denegado al catálogo
  Dado el Dispositivo en relink_required
  Cuando el agente intenta consultar el catálogo
  Entonces no reintenta en bucle y status muestra que hay que revincular

Escenario: sin autoactualización
  Dado el catálogo con una versión nueva
  Cuando pasan varias consultas
  Entonces el agente no descarga ningún paquete (el servidor de pruebas no recibe peticiones a /api/agent-releases/packages)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Comparación de versiones, una línea de log al día, estado tras `426` |
| Integración | Contra el servidor en proceso con un catálogo de pruebas y con el filtro de versión configurado para rechazar la 1 |

## Notas de diseño
- `UpdateCheckInterval` = 24 h (propuesta local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

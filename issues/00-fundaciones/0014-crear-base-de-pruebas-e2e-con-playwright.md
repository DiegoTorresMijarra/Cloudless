---
id: 0014
titulo: Crear la base de pruebas E2E con Playwright contra el stack en contenedores
epica: E0 Fundaciones
tipo: test
tamaño: M
adrs: [ADR-0017, ADR-0003]
depende_de: [0012]
estado: pendiente
---

## Contexto
ADR-0017 prevé pruebas E2E con Playwright. `tests/E2E/` solo contiene un README. Hace falta el armazón para que cada épica añada sus flujos sin rehacerlo.

## Alcance
- Proyecto Playwright en `tests/E2E/` (TypeScript, Node 22) con configuración para Chromium; el navegador se instala bajo demanda en CI.
- Arranque del stack bajo prueba: `docker compose` con el servidor y el blobstore por defecto (según 0002); la PWA la sirve el propio servidor (Host) desde la salida de `ng build`; la espera de salud usa `/health`.
- Test de humo: la PWA carga, el service worker se registra y el servidor responde `/health`.
- Convenciones: fixtures de datos reiniciables por test, nombres de test en español, artefactos (trazas, capturas, vídeo) solo en fallo.
- Job `e2e` en el CI, ejecutado solo en `push` a la rama por defecto y por `workflow_dispatch` (más lento que el resto).

## Fuera de alcance
- Flujos de negocio (cada épica aporta los suyos) y pruebas de Android real (S3/E7).

## Criterios de aceptación
```gherkin
Escenario: humo de la PWA
  Dado el stack arrancado con docker compose
  Cuando Playwright abre la URL de la PWA
  Entonces la página carga sin errores de consola y el service worker queda registrado

Escenario: el servidor no está listo
  Dado que el servidor no responde /health tras el tiempo de espera
  Cuando se lanza la suite
  Entonces falla de inmediato con un mensaje que indica qué servicio no arrancó, sin ejecutar los tests

Escenario: un test falla
  Dado un test que falla
  Cuando termina la ejecución
  Entonces se conservan la traza de Playwright y la captura como artefacto del CI

Escenario: acceso denegado a una ruta protegida
  Dado un usuario sin sesión (cuando exista la autenticación en E1)
  Cuando navega a una ruta protegida
  Entonces el helper de la suite comprueba la redirección a login (plantilla de test marcada como pendiente hasta E1)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E | Humo de PWA + servidor; plantilla del test de acceso denegado |

## Notas de diseño
- Decisión del usuario en [Q30](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): desde E1 el Host sirve la salida de `ng build` en el mismo origen que la API (issue 0035). Un contenedor nginx con esa salida queda solo como **alternativa de pruebas** (p. ej. para el test de humo si este issue se implementa antes que 0035).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

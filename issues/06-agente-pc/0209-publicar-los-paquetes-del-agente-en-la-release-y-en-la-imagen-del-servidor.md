---
id: 0209
titulo: Publicar los paquetes del agente en la release y dentro de la imagen del servidor
epica: E6 Agente PC
tipo: chore
tamaño: M
adrs: [ADR-0031, ADR-0010]
depende_de: [0013, 0181, 0207, 0208]
estado: pendiente
---

## Contexto
0013 publica binarios del agente y deja los instaladores para E6. Decisión del usuario: el servidor sirve los instaladores de la versión compatible con su hash publicado. Propuesta aplicada en [Q99](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): los paquetes van dentro de la imagen del servidor de la misma versión; firma: [Q98](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (sin firma en el MVP). Ver [backup.md §15.3](../../docs/modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente).

## Alcance
- En `release.yml`: job en `windows-latest` que construye el MSI (0207) y job en `ubuntu-latest` que construye el `.deb` y el `tar.gz` (0208), con la versión del tag.
- `release-manifest.json` con versión, fecha, protocolo y, por paquete, producto, sistema, arquitectura, tipo, nombre, tamaño y `sha256:<hex>`.
- La imagen del servidor copia los paquetes y el manifiesto a `/app/agent-packages` (`Agent:PackagesPath`); los paquetes y el manifiesto también son *assets* de la release con sus SHA-256.
- Job de CI normal que construye los paquetes sin publicar (para que un cambio que rompa el empaquetado falle en el PR).

## Fuera de alcance
- Firma Authenticode o GPG ([Q98](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). winget y `.rpm`.

## Criterios de aceptación
```gherkin
Escenario: release con paquetes
  Dado un tag v0.6.0 con la CI en verde
  Cuando se ejecuta el workflow de release
  Entonces la release contiene el MSI, el .deb, el tar.gz y release-manifest.json, y la imagen v0.6.0 tiene esos ficheros en /app/agent-packages

Escenario: el servidor publica el catálogo
  Dado la imagen v0.6.0 arrancada
  Cuando se pide GET /api/agent-releases con una Sesión Pwa
  Entonces devuelve version 0.6.0 y los tres paquetes con el mismo sha256 que el manifiesto de la release

Escenario: error, un paquete no se construye
  Dado un cambio que rompe el proyecto WiX
  Cuando se ejecuta el workflow de release
  Entonces no se publica la imagen ni la release

Escenario: permiso denegado a los jobs de construcción
  Dado los jobs que construyen el MSI y los paquetes de Linux, con solo contents: read
  Cuando uno de ellos intenta publicar en GHCR o crear la release
  Entonces falla por falta de permiso; la publicación sigue siendo el único job con contents: write y packages: write
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| CI | `actionlint`; construcción de los paquetes en los PR; prueba de humo de la imagen (arrancar y pedir el catálogo) |
| Manual | Release de prueba con un tag de prerelease en un fork |

## Notas de diseño
- La imagen crece con los paquetes (unos 200 MB entre los tres, propuesta a medir); si molesta, Q99 permite cambiar a un volumen montado.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

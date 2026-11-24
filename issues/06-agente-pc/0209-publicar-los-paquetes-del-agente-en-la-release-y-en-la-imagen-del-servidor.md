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
0013 publica binarios del agente y deja los instaladores para E6. Decisión del usuario: el servidor sirve los instaladores de la versión compatible con su hash publicado. Propuesta aplicada en [Q99](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) y confirmada por el usuario el 2026-11-09: los paquetes van dentro de la imagen del servidor de la misma versión. **Firma con minisign** (decisión del usuario U3, 2026-11-09, revisión del PR #14; resuelve [Q98](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)): la clave privada la custodia el usuario fuera del repositorio; la pública se publica en la PWA y en la documentación. Ver [backup.md §15.3](../../docs/modules/backup.md#153-catálogo-de-versiones-y-paquetes-del-agente).

## Alcance
- En `release.yml`: job en `windows-latest` que construye el MSI (0207) y job en `ubuntu-latest` que construye el `.deb` y el `tar.gz` (0208), con la versión del tag.
- `release-manifest.json` con versión, fecha, protocolo y, por paquete, producto, sistema, arquitectura, tipo, nombre, tamaño, `sha256:<hex>` y `signatureFileName`.
- **Firma minisign** de cada paquete en un job de firma: la clave privada (cifrada con su contraseña) la aporta el usuario como secreto cifrado del repositorio en GitHub Actions, nunca en el contenido del repositorio; el job falla si falta y no publica nada sin firma **(mecanismo: decisión del agente; alternativa documentada: firmar en local con `minisign -S` y subir las `.minisig` antes de publicar)**. Authenticode del MSI, opcional si el usuario aporta un certificado (`signtool`).
- **Prerrequisito humano**: la clave pública de minisign la aporta el usuario (`minisign -G`; la privada, fuera del repositorio). Hasta entonces el issue se prueba con una clave efímera de la CI y no se da por cerrado con la clave real.
- La clave pública queda en `docs/` (guía de instalación), en el `install.sh`, en el agente (`devicecloud-agent version`) y en `Agent:SigningPublicKey` del servidor.
- La imagen del servidor copia los paquetes y el manifiesto a `/app/agent-packages` (`Agent:PackagesPath`); los paquetes y el manifiesto también son *assets* de la release con sus SHA-256.
- Job de CI normal que construye los paquetes sin publicar (para que un cambio que rompa el empaquetado falle en el PR).

## Fuera de alcance
- Firma GPG (no se usa: la firma es minisign). Conseguir un certificado Authenticode (opcional, del usuario). winget y `.rpm`.

## Criterios de aceptación
```gherkin
Escenario: release con paquetes
  Dado un tag v0.6.0 con la CI en verde
  Cuando se ejecuta el workflow de release
  Entonces la release contiene el MSI, el .deb, el tar.gz, sus .minisig y release-manifest.json, la imagen v0.6.0 tiene esos ficheros en /app/agent-packages y minisign -Vm verifica cada paquete con la clave pública de la documentación

Escenario: error, falta la clave de firma
  Dado un tag sin el secreto de la clave minisign configurado
  Cuando se ejecuta el workflow de release
  Entonces el job de firma falla con un mensaje claro y no se publica ni la imagen ni la release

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
- La imagen crece con los paquetes (unos 200 MB entre los tres, propuesta a medir); el usuario confirmó Q99 (dentro de la imagen); pasar a un volumen montado exigiría una decisión nueva.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

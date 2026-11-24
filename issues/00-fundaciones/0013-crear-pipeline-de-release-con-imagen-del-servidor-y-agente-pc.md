---
id: 0013
titulo: Crear el pipeline de release con imagen del servidor y binarios del agente PC
epica: E0 Fundaciones
tipo: chore
tamaño: M
adrs: [ADR-0003, ADR-0010, ADR-0031]
depende_de: [0012]
estado: pendiente
---

## Contexto
No hay distribución definida más allá del compose. La instalación es directa (sin Google Play, ADR-0010), el agente PC es un proceso del usuario para Windows y Linux, sin servicio del sistema (ADR-0031, que sustituye a ADR-0011) y el servidor corre en Docker. Hace falta un pipeline reproducible que, al etiquetar una versión, publique los artefactos.

## Alcance
- Workflow `.github/workflows/release.yml` disparado por tags `v*.*.*`: ejecuta el CI completo y, solo si pasa, publica.
- Imagen del servidor en GHCR con etiquetas `vX.Y.Z` y `latest` (la `latest` solo para versiones sin sufijo de prerelease), construida con el Dockerfile del Host.
- Binarios autocontenidos del agente PC (`DeviceCloud.Agent.Pc`) para `win-x64` y `linux-x64` como assets de la release de GitHub, con checksums SHA-256. Los instaladores (MSI por usuario, `.deb` y `tar.gz`) y la firma minisign del catálogo de paquetes quedan para E6 (0209).
- Versionado único a partir del tag (propiedad `Version` inyectada en el build); notas de release generadas desde los commits convencionales.
- El APK firmado de Android queda fuera: la clave de firma se custodia fuera del repo (ADR-0010) y se trata en E7; el workflow deja el hueco documentado.
- Verificación del workflow con `actionlint` en el CI.

## Fuera de alcance
- Instaladores y firma de los paquetes del agente PC (E6, 0209), APK y actualización desde el servidor (E7), despliegue automático en el portátil.

## Criterios de aceptación
```gherkin
Escenario: release correcta
  Dado un tag v0.1.0 sobre un commit con CI en verde
  Cuando se ejecuta el workflow de release
  Entonces se publica la imagen en GHCR con las etiquetas v0.1.0 y latest, y la release contiene los binarios win-x64 y linux-x64 con sus SHA-256

Escenario: prerelease
  Dado un tag v0.2.0-rc.1
  Cuando se ejecuta el workflow
  Entonces se publican los artefactos sin mover la etiqueta latest y la release se marca como prerelease

Escenario: CI en rojo
  Dado un tag sobre un commit cuyos tests fallan
  Cuando se ejecuta el workflow
  Entonces no se publica ningún artefacto

Escenario: permisos insuficientes
  Dado que el token del workflow no tiene permiso para escribir en GHCR
  Cuando intenta publicar la imagen
  Entonces el job falla con un mensaje claro, sin dejar una release a medias (la release se crea al final)

Escenario: tag mal formado
  Dado un tag que no cumple vX.Y.Z
  Cuando se empuja
  Entonces el workflow no se dispara
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| CI | `actionlint` sobre los workflows; `dotnet publish` de ambos RID en el job de CI normal |
| Manual | Release de prueba con un tag de prerelease en un fork o repositorio de pruebas |

## Notas de diseño
- Permisos mínimos del workflow: `contents: write` y `packages: write` solo en el job de publicación.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

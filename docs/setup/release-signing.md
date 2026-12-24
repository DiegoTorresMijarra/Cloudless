# Firma de los paquetes del agente (issue 0209)

La release publica el MSI, el `.deb` y el `tar.gz` del agente con `release-manifest.json` y sus firmas [minisign](https://jedisct1.github.io/minisign/), y los mete en la imagen del servidor. Sin la clave pública real y sus secretos, la release falla en su primer job, antes de construir o publicar nada.

## Configurar la clave (una sola vez, lo haces tú)

No pegues nunca la clave privada ni su contraseña en un chat, un issue o un commit.

1. En tu equipo, **fuera del repositorio**, genera el par y ponle una contraseña larga:
   ```bash
   minisign -G -p minisign.pub -s <carpeta segura>/minisign.key
   ```
   Guarda `minisign.key` y la contraseña donde guardes tus secretos, con copia. Si se pierden, habrá que cambiar de clave: quien compruebe un paquete nuevo con la clave pública antigua verá que no corresponde, y habrá que avisar del cambio (el agente no comprueba firmas por sí mismo).
2. Sustituye `installers/agent-signing-key.pub` por tu `minisign.pub` (solo la pública) y haz commit. Es el único sitio donde se configura: de él salen la clave compilada en el agente, la de `install.sh` y `Agent:SigningPublicKey` de la imagen. No dejes «test» ni «provisional» en su primera línea.
3. En GitHub, en *Settings > Secrets and variables > Actions > New repository secret*, crea:
   | Secreto | Contenido |
   |---|---|
   | `MINISIGN_SECRET_KEY` | El contenido completo de `minisign.key` (sus dos líneas) |
   | `MINISIGN_PASSWORD` | La contraseña de la clave |

La CI normal no usa estos secretos: genera en cada ejecución un par desechable que no se guarda.

## Probarlo en un fork

Con la clave (mejor otra, solo para el fork) y los dos secretos configurados en el fork, sube una etiqueta de prerelease, por ejemplo `v0.0.1-rc.1`. Comprueba que la release lleva los tres paquetes, sus `.minisig`, `release-manifest.json` (con su `.minisig`) y `SHA256SUMS`, y que la imagen de GHCR del fork los ofrece en `GET /api/agent-releases`. No marca `latest`.

## Comprobar una descarga

```bash
minisign -Vm <fichero> -p minisign.pub
```

## Alternativa: firmar en local

Si no quieres dejar la clave privada en GitHub. El workflow `Release` exige los secretos, así que con esta vía la imagen y la release se publican a mano (desde Linux, con el MSI construido en Windows):

```bash
V=1.0.0
# El commit que vas a construir: sin cambios locales y ya subido al remoto.
git status --porcelain && SHA=$(git rev-parse HEAD)
KEY=$(scripts/agent-release.sh public-key installers/agent-signing-key.pub)
installers/linux/build-packages.sh --version $V --public-key "$KEY" --output dist
# En Windows: installers/windows/build-msi.ps1 -Version 1.0.0 -Output dist -PublicKey <clave>; copia el MSI a dist.
scripts/agent-release.sh manifest --version $V --dir dist
MINISIGN_SECRET_KEY_FILE=<carpeta segura>/minisign.key \
  scripts/agent-release.sh sign --version $V --dir dist --public-key-file installers/agent-signing-key.pub   # pide la contraseña una vez
scripts/agent-release.sh verify --version $V --dir dist --public-key-file installers/agent-signing-key.pub
docker build -f src/Server/DeviceCloud.Host/Dockerfile --build-context agent-packages=dist \
  --build-arg VERSION=$V --build-arg AGENT_SIGNING_PUBLIC_KEY="$KEY" -t ghcr.io/<propietario>/devicecloud-server:v$V .
```

`git status --porcelain` no debe mostrar nada. Después, `docker push` y la release:

```bash
gh release create v$V dist/* --target "$SHA"        # añade --prerelease si la versión lleva sufijo
```

No subas a la release nada que no esté en `dist`. Antes de ejecutarlo, ten en cuenta que:

- Sin `--target`, `gh` crea la etiqueta en la rama por defecto, que puede no ser el commit que has construido. `--target` solo se aplica si la etiqueta `v$V` no existe todavía; si existe, comprueba que apunta a `$SHA`.
- Crear la etiqueta lanza el workflow `Release`. Sin los secretos falla en su primer job y no publica nada, pero queda una ejecución en rojo. Para evitarla, `gh workflow disable Release` antes y `gh workflow enable Release` después.

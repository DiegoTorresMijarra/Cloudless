# Firma de la release: paquetes del agente y APK de Android (issues 0209 y 0252)

La release publica el MSI, el `.deb`, el `tar.gz` del agente y el APK de Android con `release-manifest.json` y sus firmas [minisign](https://jedisct1.github.io/minisign/), y los mete en la imagen del servidor. Hacen falta dos claves distintas: la de minisign (firma todos los paquetes y el manifiesto) y la de Android (firma el APK). Sin las dos, con sus secretos y sus valores públicos en el repositorio, la release falla en su primer job, antes de construir o publicar nada.

## Configurar la clave de minisign (una sola vez, lo haces tú)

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

## Configurar la clave de Android (una sola vez, lo haces tú)

**Si pierdes este *keystore* o su contraseña, no podrás actualizar la app instalada**: Android solo acepta una actualización firmada con la misma clave, así que habría que desinstalar la app (se pierde su configuración y hay que volver a vincular el móvil) e instalar la nueva. Guárdalo con copia, fuera del repositorio. No pegues nunca el *keystore* ni su contraseña en un chat, un issue o un commit.

1. En tu equipo, **fuera del repositorio**, crea un *keystore* PKCS12 con **una sola clave** (con JDK 17 o posterior). `keytool` pide la contraseña; en PKCS12 la del *keystore* y la de la clave son la misma:
   ```bash
   keytool -genkeypair -keystore <carpeta segura>/devicecloud-release.p12 -storetype PKCS12 \
     -alias devicecloud -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=Device Cloud"
   ```
2. Saca la huella SHA-256 del certificado (es pública):
   ```bash
   keytool -list -v -keystore <carpeta segura>/devicecloud-release.p12 -storetype PKCS12 | grep 'SHA256:'
   ```
3. Escribe esa huella (los 32 pares hexadecimales con `:`, sin `SHA256:`) como única línea sin `#` de `installers/android-signing-certificate.sha256`, sustituyendo el comentario «PROVISIONAL», y haz commit. La release comprueba el APK firmado contra este fichero.
4. En GitHub, en *Settings > Secrets and variables > Actions > New repository secret*, crea:
   | Secreto | Contenido |
   |---|---|
   | `ANDROID_KEYSTORE_BASE64` | El *keystore* en base64: `base64 -w0 <carpeta segura>/devicecloud-release.p12` |
   | `ANDROID_KEYSTORE_PASSWORD` | La contraseña del *keystore* |

Solo el paso que firma (job `sign-android`) recibe el *keystore* y la contraseña; los jobs de PR no los ven. La CI normal firma con una clave desechable que genera en el propio job y no guarda: un APK de la CI no sirve para publicar ni para actualizar una app publicada.

### `versionCode`

Sale de la etiqueta: `major*10000 + minor*100 + patch`, así que `minor` y `patch` no pueden pasar de 99. Las prereleases tienen el `versionCode` de su versión (`v1.2.0-rc.1`, `v1.2.0-rc.2` y `v1.2.0` dan 10200): se permite con un aviso en el workflow, pero Android no ofrece una como actualización de otra (para pasar de una `rc` a la final en el móvil hay que instalar el APK a mano). La release falla si el código baja respecto de una release ya publicada, o si se publica una prerelease después de su versión final.

## Probarlo en un fork

Con las claves (mejor otras, solo para el fork), los cuatro secretos configurados en el fork y sus valores públicos en `installers/`, sube una etiqueta de prerelease, por ejemplo `v0.0.1-rc.1`. Comprueba que la release lleva los cuatro paquetes (incluido `devicecloud-android-0.0.1-rc.1.apk`), sus `.minisig`, `release-manifest.json` (con su `.minisig`) y `SHA256SUMS`, y que la imagen de GHCR del fork los ofrece en `GET /api/agent-releases`. No marca `latest`.

## Comprobar una descarga

```bash
minisign -Vm <fichero> -p minisign.pub
```

En la primera instalación del APK, comprueba además que la huella de su certificado es la de `installers/android-signing-certificate.sha256` (la PWA la muestra junto a la descarga):

```bash
apksigner verify --print-certs devicecloud-android-<versión>.apk
```

`apksigner` la imprime en minúsculas y sin `:`.

## Alternativa: firmar en local

Si no quieres dejar las claves privadas en GitHub. El workflow `Release` exige los secretos, así que con esta vía la imagen y la release se publican a mano (desde Linux, con el MSI construido en Windows):

```bash
V=1.0.0
# El commit que vas a construir: sin cambios locales y ya subido al remoto.
git status --porcelain && SHA=$(git rev-parse HEAD)
KEY=$(scripts/agent-release.sh public-key installers/agent-signing-key.pub)
gh release list   # comprueba que ninguna versión publicada tiene un versionCode mayor
installers/linux/build-packages.sh --version $V --public-key "$KEY" --output dist
# En Windows: installers/windows/build-msi.ps1 -Version 1.0.0 -Output dist -PublicKey <clave>; copia el MSI a dist.
# APK: JDK 21, Node, Android SDK (ANDROID_HOME) con platforms;android-36 y build-tools;36.0.0.
CODE=$(scripts/android-release.sh version-code $V)
(cd src/Web/devicecloud-pwa && npm ci && npx ng build --configuration android && npx cap sync android)
(cd src/Web/devicecloud-pwa/android && ./gradlew assembleRelease -Pdevicecloud.versionName=$V -Pdevicecloud.versionCode=$CODE)
read -rs -p 'Contraseña del keystore: ' ANDROID_KEYSTORE_PASSWORD && export ANDROID_KEYSTORE_PASSWORD
ANDROID_KEYSTORE_FILE=<carpeta segura>/devicecloud-release.p12 scripts/android-release.sh sign \
  --apk src/Web/devicecloud-pwa/android/app/build/outputs/apk/release/app-release-unsigned.apk \
  --out dist/devicecloud-android-$V.apk --cert-file installers/android-signing-certificate.sha256
unset ANDROID_KEYSTORE_PASSWORD
scripts/android-release.sh verify --apk dist/devicecloud-android-$V.apk --version $V --cert-file installers/android-signing-certificate.sha256
scripts/android-release.sh info --apk dist/devicecloud-android-$V.apk > apk-info.json   # fuera de dist
scripts/agent-release.sh manifest --version $V --dir dist --apk-info apk-info.json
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

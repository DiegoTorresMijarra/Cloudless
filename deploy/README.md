# deploy/

Infraestructura de desarrollo y de spikes con Docker Compose. Incluye el servicio `devicecloud-server` (`DeviceCloud.Host`, issue 0012), PostgreSQL, el blobstore y el proxy inverso opcional.

## Preparar `.env`

```bash
cd deploy
cp .env.example .env    # cambia los valores de ejemplo; .env está en .gitignore y nunca se sube
```

`docker compose` falla con un mensaje claro si faltan `POSTGRES_PASSWORD`, `BLOBSTORE_ACCESS_KEY` o `BLOBSTORE_SECRET_KEY`.

Antes del primer `docker compose up`, genera **una sola vez** el certificado del anillo y guarda su copia (ver [Certificado del anillo](#certificado-del-anillo)):

```bash
./init-secrets.sh       # deja secrets/dataprotection.pfx; sin él el servidor no arranca
```

## Levantar los servicios

| Comando | Qué arranca |
|---|---|
| `docker compose up -d` | Solo PostgreSQL (puerto `POSTGRES_PORT`, por defecto 5432) |
| `docker compose --profile seaweedfs up -d` | PostgreSQL + SeaweedFS (S3 en `BLOBSTORE_S3_PORT`, por defecto 9000) |
| `docker compose --profile rustfs up -d` | PostgreSQL + RustFS (S3 en `BLOBSTORE_S3_PORT`, por defecto 9000) |

| `docker compose --profile rustfs --profile proxy up -d` | Lo anterior + Caddy (HTTPS en `PROXY_HTTPS_PORT`) delante del servidor |

El servidor (`devicecloud-server`) arranca siempre, tras esperar a PostgreSQL (`depends_on: service_healthy`). Activa **un solo** perfil de blobstore a la vez: los dos publican el mismo puerto S3 y el alias de red `blobstore`, de modo que el adaptador `BlobStore.S3` solo cambia de configuración (ADR-0005). El motor por defecto lo decide el spike S1 (issues 0001 y 0002).

**Imágenes de los motores S3, fijadas por digest** (decisión del usuario, 2026-12-01). Con `chrislusf/seaweedfs:latest`, una versión nueva rompía la suite de contrato con «internal error». Se fijaron las versiones con las que pasa entera, antes de que el spike 0002 elija motor y versión; ese spike revisará los digests.

| Motor | Imagen |
|---|---|
| SeaweedFS | `chrislusf/seaweedfs@sha256:7ca46aeae2f223b37e5d91593c17ab37738eec6df6ab69b48a0487f7643342b9` (la `latest` del 23-11-2026) |
| RustFS | `rustfs/rustfs@sha256:ee717072290bec9b11abfc0365f8310b00df1cd9b3639943edae47bdef05044a` (la `latest` del 15-11-2026) |

El mismo digest aparece en tres sitios que deben cambiar a la vez: `deploy/docker-compose.yml`, `tests/Contracts/Engines/S3EngineContainer.cs` (lo usan la suite de contrato y, por enlace, el harness `spikes/s1-blobstore`) y `docs/setup/cloud-setup.sh`.

Para parar: `docker compose --profile seaweedfs down` (o el perfil que uses). Añade `-v` para borrar también los volúmenes de datos.

## Servidor (`devicecloud-server`)

- **Imagen**: `src/Server/DeviceCloud.Host/Dockerfile`, multi-etapa (restore cacheado por `csproj`, imagen final `aspnet` sin SDK), `ARG VERSION` y etiquetas `org.opencontainers.image.*`. Detrás de un proxy que inspecciona TLS: `docker build --build-context extra-ca=<dir con .crt> ...` (por defecto vacío).
- **Contenedor**: usuario no root (`app`, uid 1654), `read_only: true`, `tmpfs` en `/tmp`, `cap_drop: ALL`, `no-new-privileges`; solo escribe en los volúmenes `staging` (`/var/lib/devicecloud/staging`) y `data` (`/var/lib/devicecloud/data`).
- **Blobs**: el almacén FileSystem (issue 0046) vive en el volumen `data`: `Storage__BlobStore__FileSystem__RootPath=/var/lib/devicecloud/data/blobs` (el valor por defecto `/data/blobs` no es escribible con el sistema de ficheros de solo lectura y el servidor no arrancaría). La raíz es de un solo proceso: no la compartas con otra instancia. Si no es un directorio escribible, el servidor se detiene con `Device Cloud cannot start: ...` y la ruta; `verify-compose.sh stack` comprueba que la raíz existe.
- **Healthcheck**: la imagen no lleva `curl` ni `wget`; se sondea `/health` con `/dev/tcp` de bash (sin herramientas pesadas).
- **Publicación**: `SERVER_BIND` (por defecto `127.0.0.1`) y `SERVER_PORT` (8080). Con el perfil `proxy`, deja `SERVER_BIND=127.0.0.1`: solo Caddy es accesible desde fuera. Compose no permite quitar `ports` por perfil, de ahí el enlace a loopback.
- **HTTPS para la PWA**: fuera de `localhost`, la PWA necesita HTTPS. Sin él, el navegador no guarda la cookie `__Host-dc.auth` del login y no ofrece `crypto.subtle` (PKCE), Web Locks ni el *service worker*. Usa el perfil `proxy` (Caddy con TLS) o tu propio proxy con certificado. Además, la PWA solo funciona desde una URL que esté en `Identity__PublicUrls__*` (en el compose, `PUBLIC_URL`): el `redirect_uri` del login se compara de forma exacta (ADR-0018). Abrirla por la IP o por otro nombre que no esté en la lista hace que el login falle.
- **`/metrics`**: su puerto **no se publica** en el compose; si lo activas, enlázalo a una interfaz privada (ver Observabilidad).
- **Cabeceras reenviadas** (`Network__ForwardedHeaders__*`, ADR-0018): apagadas por defecto. Con `NETWORK_FORWARDED_HEADERS_ENABLED=true` solo se aceptan `X-Forwarded-For/Proto` del proxy de confianza (`PROXY_IP`, por defecto `172.28.0.10`, IP fija de Caddy en la subred `INTERNAL_SUBNET`), con `ForwardLimit = 1`. Activadas con `KnownProxies` y `KnownNetworks` vacíos, el Host no arranca y lo explica.
- **CORS de la app Android** (`Network:Cors:AppOrigins`, [identity.md](../docs/modules/identity.md) §14.2): lista de orígenes `esquema://host[:puerto]`, sin ruta, comodín ni barra final. Por defecto, `https://localhost` (el del WebView de la app). En el compose, `NETWORK_CORS_APP_ORIGIN` fija el primer origen y `Network__Cors__AppOrigins__1` (en el `environment` del servidor) añade otro; para desactivar CORS, sustituye la línea `Network__Cors__AppOrigins__0` por `Network__Cors__AppOrigins: ""`. Un valor que no sea un origen impide arrancar (`Device Cloud cannot start: ...`).
- **Caddy no deja tickets en ningún log**: `log_skip /api/content/*` quita las peticiones del log de acceso, y un filtro `request>uri` del log por defecto reescribe `/api/content/<ticket>?...` como `/api/content/[redacted]`. El filtro cubre el log de errores (`http.log.error`), que con el servidor caído registra la URI completa y `log_skip` no alcanza. `verify-compose.sh proxy` lo comprueba parando el servidor.
- **Certificado del anillo**: secreto `dataprotection_cert` en `/run/secrets/dataprotection_cert`, de solo lectura (ver [Certificado del anillo](#certificado-del-anillo)).
- **Verificación**: `deploy/verify-compose.sh config|stack|proxy|exclusive|all` (con `EXTRA_CA_DIR` para el caso del proxy TLS). `stack` y `proxy` generan un certificado desechable con `init-secrets.sh` en un directorio temporal (nunca tocan `deploy/secrets/`); `stack` comprueba además que el servidor no puede escribir ni borrar el certificado y que otro certificado le impide arrancar sin cambiar el anillo. CI ejecuta `config`.

## Certificado del anillo

El servidor guarda en PostgreSQL el anillo de claves de Data Protection, que protege sus secretos: las claves de firma y cifrado de los tokens y, más adelante, las credenciales de los Destinos y de los webhooks. Cada clave del anillo va cifrada con un certificado de la instalación que **no está en la base de datos**: un volcado o una copia del volumen de PostgreSQL no basta para leer esos secretos ([ADR-0046](../docs/adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)).

### Instalación

```bash
cd deploy
./init-secrets.sh
```

- Crea `deploy/secrets/dataprotection.pfx` con la orden `keyring create-certificate` de la propia imagen del servidor (`docker run --rm`, con el usuario no root del contenedor; si la imagen no existe, la construye antes). Detrás de un proxy que inspecciona TLS: `EXTRA_CA_DIR=<dir con .crt> ./init-secrets.sh`.
- Certificado autofirmado RSA de 3072 bits, `CN=DeviceCloud Data Protection`, válido 100 años, en un PFX **sin contraseña**. Lo protegen los permisos: propietario el usuario del contenedor (uid 1654) y modo `0400`, de modo que nadie más en la máquina lo lee.
- **Nunca sobrescribe**: si el fichero ya existe, no hace nada y lo dice. La orden del contenedor también se niega (`certificate_exists`, código de salida 1).
- La salida muestra la huella SHA-1 (la que guarda cada clave del anillo) y la SHA-256 del fichero. Anótalas con la copia.
- `deploy/secrets/` está en `.gitignore`. El compose lo monta como el secreto `dataprotection_cert`, de solo lectura, en `/run/secrets/dataprotection_cert` (`DataProtection__CertificatePath`), fuera del volumen `postgres-data`. El servidor no puede modificarlo ni borrarlo.

Si se ejecuta `docker compose up` sin el fichero, el servidor no llega a crearse: Docker falla con `bind source path does not exist: …/deploy/secrets/dataprotection.pfx`.

### Copia de seguridad

Haz la copia **en cuanto lo generes**: sin este fichero el servidor no puede leer el anillo.

```bash
sudo cp deploy/secrets/dataprotection.pfx <destino> && sudo chown "$USER" <destino>   # el fichero es del uid 1654
```

- Guárdala **fuera del servidor**: en un gestor de contraseñas (como adjunto) o en un soporte cifrado.
- **Nunca** junto a los discos de export ni en la nube de la réplica: quien tuviera a la vez la copia y un volcado podría leer los secretos.
- Un servidor reconstruido desde un export o desde la réplica **no** necesita este certificado: el anillo no viaja y el servidor nuevo genera el suyo con `init-secrets.sh`.

### Qué protege y qué no

- Protege los secretos ante el robo o la copia de la base de datos sola: volcados, copias del volumen `postgres-data` hechas sin `deploy/secrets/`.
- **No** protege ante el robo del host entero con el disco sin cifrar, ni ante quien tenga `root` en el host en marcha: la base de datos y el certificado están en el mismo disco. La mitigación es cifrar el disco del host (LUKS, [ADR-0014](../docs/adr/0014-cifrado.md)).

### Caducidad

La caducidad **no tiene efecto**: un certificado caducado sigue cifrando y descifrando, y no hay aviso ni rotación automática. El servidor registra al arrancar la huella y la fecha de caducidad (`Data Protection ring encrypted with certificate …`).

### Rotación

Manual y solo si hace falta, por ejemplo si sospechas que alguien ha copiado el PFX. Las claves existentes del anillo **siguen cifradas con el certificado anterior**, que se conserva montado en la práctica para siempre:

1. Renombra el actual como anterior, conservando propietario y permisos: `sudo mv deploy/secrets/dataprotection.pfx deploy/secrets/dataprotection-previous-1.pfx`.
2. Genera el nuevo con `./init-secrets.sh` (nunca sobrescribe, por eso el paso 1 va antes) y haz su copia de seguridad.
3. En `docker-compose.yml`, descomenta el secreto `dataprotection_cert_previous_1` (en `secrets:` de primer nivel y del servicio) y `DataProtection__PreviousCertificatePaths__0`.
4. Recrea el servidor: `docker compose up -d --force-recreate devicecloud-server`. Compose no detecta solo el cambio del fichero de un secreto.
5. Comprueba el log: las claves nuevas se cifran con el actual y las antiguas se descifran con el anterior. Si el log avisa de que un anterior no lo usa ninguna clave (`… is used by no key of the ring: it could be retired`), se podría retirar. Retirarlo mientras alguna clave lo use equivale a perderlo.

Para un segundo anterior, añade `dataprotection_cert_previous_2` y `DataProtection__PreviousCertificatePaths__1` de la misma forma.

### Si el servidor no arranca por el certificado

El servidor nunca regenera claves en silencio: si no puede abrir el anillo, termina con código 1 antes de tocar nada y escribe en la salida de error `Device Cloud cannot start: <código>: …`, con las huellas esperadas y las montadas (`docker compose logs devicecloud-server`).

| Código | Qué pasa | Qué hacer |
|---|---|---|
| `certificate_missing` | No existe el fichero de `DataProtection:CertificatePath` o de un anterior (dice la ruta) | Ejecuta `./init-secrets.sh` en una instalación nueva, o restaura el fichero desde tu copia |
| `certificate_invalid` | El fichero no es un PFX legible, no es RSA o no tiene clave privada | Restaura el fichero desde tu copia |
| `key_ring_certificate_mismatch` | Alguna clave del anillo está cifrada con un certificado que no está montado, o no se descifra con él | Monta el certificado cuya huella pide el mensaje, como actual o como anterior (rotación, paso 3) |
| `key_ring_unencrypted_key` | Hay una clave del anillo sin cifrar con certificado, que nunca debería existir | No arranques el servidor y revisa quién ha escrito en la tabla `identity.data_protection_keys` |
| `key_ring_missing` | El anillo está vacío pero hay claves de OpenIddict guardadas: se ha borrado el anillo | Restaura la base de datos; si no es posible, sigue el procedimiento de certificado perdido |

**Certificado perdido**: si no tienes ninguna copia del certificado que cifró el anillo, los secretos que protege no se pueden recuperar. El procedimiento para regenerar las claves conservando las contraseñas de los usuarios (`keyring reset --lost-certificate`) lo especifica el [issue 0449](../issues/11-replica/0449-regenerar-las-claves-tras-perder-el-certificado-del-anillo.md) y se documentará aquí cuando esté implementado.

## Primer arranque: código de instalación

Mientras no exista ningún usuario, el servidor imprime en su salida estándar un **código de instalación** de un solo uso (`XXXX-XXXX-XXXX`) y el asistente de la PWA lo exige para crear el superadmin. Léelo con:

```bash
docker compose logs devicecloud-server | grep -A1 "Installation code"
```

El código vive solo en memoria: cada reinicio mientras el primer arranque siga pendiente genera uno nuevo (lee el último) y deja de valer en cuanto se completa el asistente. No se escribe en los logs exportados por OpenTelemetry. Completa el asistente desde la red local **antes** de exponer el servidor a Internet (ADR-0018); `POST /api/setup` tiene límite de peticiones por dirección (`Identity__RateLimitPerMinute`, 10 por defecto).

## Recuperar el acceso del superadmin

Si el superadmin olvida su contraseña o queda bloqueado, el propietario del servidor la recupera **desde la consola del servidor**, nunca desde la API ni la PWA. Con el servicio en marcha:

```bash
docker compose exec devicecloud-server dotnet DeviceCloud.Host.dll identity recover --user <nombre>
```

La orden se ejecuta dentro del contenedor, con su misma configuración (`ConnectionStrings__DeviceCloud`, `Identity__PublicUrls__*`), y no arranca otro servidor:

1. Comprueba que `<nombre>` es un superadmin activo. Para un `user` o un `admin` se niega (`user_not_superadmin`): ellos recuperan el acceso con un enlace de restablecimiento que les envía un administrador.
2. Lo desbloquea, con la misma operación que el desbloqueo desde la administración de usuarios.
3. Invalida sus enlaces anteriores y escribe en la **salida estándar** un enlace de restablecimiento de contraseña (`<URL pública>/invitation#...`), que caduca según `Identity__InvitationLifetime` (72 h por defecto). Ábrelo en el navegador, elige la contraseña nueva e inicia sesión. Al aceptarlo se cierran las sesiones abiertas de la PWA y de las aplicaciones OAuth del superadmin.
4. Queda auditado como `identity.recovery.used`, con el principal `system`.

El enlace usa la URL canónica (`Identity__PublicUrls__0`). Para generarlo con otra de las URLs configuradas, añade `--public-url`, por ejemplo `--public-url https://nube.ejemplo.org`. Una URL que no esté en `Identity__PublicUrls__*` se rechaza (`public_url_not_configured`).

El enlace solo aparece en la salida de la orden, en tu terminal: no va a los logs del servidor (`docker compose logs`) ni a OpenTelemetry. Los logs de la propia orden salen por la salida de error, en el mismo JSON del servidor y sin el enlace. Trata el enlace como una contraseña: quien lo abra antes que tú fija la contraseña del superadmin.

| Código de salida | Significado |
|---|---|
| `0` | Superadmin desbloqueado y enlace escrito |
| `1` | Rechazada (`user_not_found`, `user_not_superadmin`, `user_not_active`, `public_url_not_configured`) o error de configuración o de base de datos; el motivo sale por la salida de error |
| `2` | Orden u opciones incorrectas; se muestra el uso |

`dotnet DeviceCloud.Host.dll help` lista las órdenes disponibles. La orden no aplica migraciones: el servidor tiene que haber arrancado al menos una vez contra esa base de datos.

## Ajustes de Identity

El servidor lee la sección `Identity` de la configuración (variables de entorno `Identity__<Ajuste>`; las listas con índice, `Identity__PublicUrls__0`). Se validan al arrancar: un valor fuera de rango o una URL pública ausente o no absoluta impide arrancar el servidor, con un mensaje que nombra el ajuste (`Identity:<Ajuste>`) y el rango admitido. Las duraciones se escriben como `hh:mm:ss` o `d.hh:mm:ss`.

El compose solo expone `PUBLIC_URL` (obligatoria en la práctica; por defecto `http://localhost:8080`), que pasa a `Identity__PublicUrls__0`: es la URL canónica de los enlaces que genera el servidor. Para el resto, añade la variable `Identity__...` a `environment` del servicio `devicecloud-server`.

Los ajustes de negocio (`Identity__LockoutDuration`, `Identity__AccountLockoutThresholdInternet` y los de Storage, Backup e Ingest que lista `.env.example`) solo **siembran el valor inicial** (ADR-0029): una vez editados en el servidor, manda el valor editado y la variable se ignora.

| Variable | Por defecto | Rango |
|---|---|---|
| `Identity__PublicUrls__0` (y `__1`, ...) | obligatoria (la primera es la canónica) | URLs absolutas `http`/`https` |
| `Identity__AccessTokenLifetime` | `00:15:00` | 5 min–60 min |
| `Identity__PwaRefreshLifetime` | `30.00:00:00` | 1–90 días |
| `Identity__DeviceRefreshLifetime` | `180.00:00:00` | 7–730 días |
| `Identity__RefreshReuseLeeway` | `00:00:00` | 0–30 s |
| `Identity__DeviceRefreshReuseLeeway` | `00:00:10` | 0–60 s |
| `Identity__DeviceLinkCodeLifetime` | `00:10:00` | 2–30 min |
| `Identity__InvitationLifetime` | `3.00:00:00` | 1 h–14 días |
| `Identity__Reauthentication__ProofLifetime` | `00:05:00` | 1–15 min |
| `Identity__LockoutDuration` | `00:15:00` | 1 min–24 h |
| `Identity__LockoutScope` | `Account` | `Account`, `AccountAndSourceAddress` |
| `Identity__AccountLockoutThresholdInternet` | `50` | 20–500 |
| `Identity__ApiTokenMaxLifetime` | `365.00:00:00` | 1–730 días |
| `Identity__RateLimitPerMinute` | `10` | 1–1000 |
| `Identity__Argon2__MemoryKiB` / `Iterations` / `Parallelism` | `65536` / `3` / `1` | 19456–1048576 / 2–10 / 1–16 (mínimo OWASP); se leen al arrancar |
| `Identity__LockoutThreshold` | `5` | **fijo**: cualquier otro valor impide arrancar |

## Disco externo (`/media`)

El bloque `/media` del servicio `devicecloud-server` en `docker-compose.yml` está **comentado**: monta `EXTERNAL_DISKS_DIR` (por defecto `/media`) del host en `/media` del contenedor con propagación `rslave`, para que los discos USB conectados en caliente aparezcan sin reiniciar (ADR-0019).

- El montaje es de **lectura y escritura**: el servidor escribe el export en el disco (`DeviceCloud-Export/...`, `.devicecloud/manifest.sqlite`, `.devicecloud/trash/`) y reconoce el disco por el marcador `DeviceCloud-Export/.devicecloud-target.json`.
- Se activa (descomentándolo en `devicecloud-server`) tras validar el procedimiento en el portátil real (spike S4, issues 0007 y 0008; material en `spikes/s4-usb-docker/`).
- Requisito del host: el punto de montaje debe tener propagación `shared` (`findmnt -o TARGET,PROPAGATION /media`).

## Proxy inverso y tickets de descarga

La PWA descarga y reproduce el contenido con **tickets de descarga** que van en la ruta de `/api/content/{ticket}` (E5, [storage.md §12.4](../docs/modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)). Un ticket da acceso de lectura a un contenido mientras vive (de un solo uso para las descargas; hasta 1 h para la vista previa), así que **no debe quedar en ningún log**:

- El servidor ya redacta `/api/content/*` en sus logs y trazas.
- El proxy inverso del perfil `proxy` (Caddy, issue 0012) **no debe registrar la ruta ni la *query* de las peticiones a `/api/content/*`**, ni en el log de acceso ni en el de errores: `log_skip` solo afecta al de acceso, así que hace falta además un filtro del campo `request>uri` en el log por defecto (en Caddy, `format filter` con `request>uri regexp` que sustituya el ticket por `[redacted]`). Está configurado así en `deploy/Caddyfile`.
- Si usas otro proxy (Nginx, Traefik, el de un router), aplica la misma regla. Es una nota a ADR-0018 (exposición de red), que no se edita.

## MCP (`/mcp`)

Los clientes de IA entran por `/mcp` y descubren cómo autorizarse en `/.well-known/oauth-protected-resource/mcp`. El proxy inverso tiene que reenviar las dos rutas sin quitar la cabecera `Authorization` (el `deploy/Caddyfile` ya reenvía todo).

- Las direcciones que anuncia y acepta salen de `Identity:PublicUrls`: cada entrada da un recurso `{PublicUrl}/mcp`, la primera es la canónica (emisor OAuth), y al retirar una dejan de valer los tokens emitidos para ella. Una petición de navegador (cabecera `Origin`) solo se admite desde una de esas direcciones.
- Si no vas a conectar ninguna IA, apágalo con el ajuste `Mcp:Enabled = false` (responde `404`). Para usarlo desde Internet hace falta HTTPS; los límites de peticiones y de llamadas simultáneas ya están activos ([mcp.md §8](../docs/modules/mcp.md#8-límites-y-dos)).

## Observabilidad

El Host (`DeviceCloud.Host`) emite trazas (ASP.NET Core y `HttpClient`) y métricas (ASP.NET Core, `HttpClient` y runtime). Todo está **apagado por defecto**: sin configuración no se conecta con ningún colector. Se configura con la sección `Observability` de `appsettings.json` o con variables de entorno (`__` como separador).

| Variable | Por defecto | Efecto |
|---|---|---|
| `Observability__Otlp__Enabled` (compose: `OBSERVABILITY_OTLP_ENABLED`) | `false` | Activa el exportador OTLP de trazas y métricas |
| `Observability__Otlp__Endpoint` (`OBSERVABILITY_OTLP_ENDPOINT`) | `http://localhost:4317` | Colector. Con `HttpProtobuf` se le añade `/v1/traces` y `/v1/metrics` |
| `Observability__Otlp__Protocol` (`OBSERVABILITY_OTLP_PROTOCOL`) | `Grpc` | `Grpc` o `HttpProtobuf` |
| `Observability__Metrics__Prometheus__Enabled` (`OBSERVABILITY_PROMETHEUS_ENABLED`) | `false` | Activa `/metrics` (formato Prometheus) |
| `Observability__Metrics__Prometheus__Port` (`OBSERVABILITY_PROMETHEUS_PORT`) | `9464` | Puerto local que sirve `/metrics` |

Con el compose, las variables van en `deploy/.env` con los nombres `OBSERVABILITY_*` (la columna entre paréntesis): el compose las traduce a `Observability__*` en el contenedor. Las líneas `Observability__...` escritas directamente en `.env` **no** llegan al contenedor. El Host no arranca si el puerto de Prometheus coincide con uno de `ASPNETCORE_URLS` que no sea de loopback (o con el 5000 sin `ASPNETCORE_URLS`).

Ejemplo con un colector OTLP en la propia máquina (en el servicio del servidor del compose):

```yaml
environment:
  Observability__Otlp__Enabled: "true"
  Observability__Otlp__Endpoint: "http://otel-collector:4317"
```

- **`/metrics` nunca sale por el puerto público** (ADR-0018). Si lo activas, el Host solo lo sirve en `Observability__Metrics__Prometheus__Port` y en ese puerto no sirve nada más. Debes enlazar ese puerto a una interfaz privada: añádelo a `ASPNETCORE_URLS` (por ejemplo `http://+:8080;http://127.0.0.1:9464`) y publícalo en el compose solo hacia `127.0.0.1` o la interfaz VPN.
- El exportador de consola solo se usa con `ASPNETCORE_ENVIRONMENT=Development`. En producción los logs salen en JSON (una línea por entrada, con `traceId`).
- Logs y trazas pasan por un componente de redacción: los secretos con prefijo `dc_ak_`, `dc_ai_`, `dc_rp_` y `dc_cs_` se registran como `dc_xx_[REDACTED]`, las URL de las llamadas salientes se reducen a `esquema://host:puerto` y `/api/content/{ticket}` se registra con su plantilla.
- `/health` es la comprobación de vida; `/health/ready` ejecuta las comprobaciones de disponibilidad que registren los módulos y responde 503 con los nombres de las que fallan.

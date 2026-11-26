# deploy/

Infraestructura de desarrollo y de spikes con Docker Compose. El contenedor del servidor (`DeviceCloud.Host`) todavía no está aquí: lo añade el issue 0012.

## Preparar `.env`

```bash
cd deploy
cp .env.example .env    # cambia los valores de ejemplo; .env está en .gitignore y nunca se sube
```

`docker compose` falla con un mensaje claro si faltan `POSTGRES_PASSWORD`, `BLOBSTORE_ACCESS_KEY` o `BLOBSTORE_SECRET_KEY`.

## Levantar los servicios

| Comando | Qué arranca |
|---|---|
| `docker compose up -d` | Solo PostgreSQL (puerto `POSTGRES_PORT`, por defecto 5432) |
| `docker compose --profile seaweedfs up -d` | PostgreSQL + SeaweedFS (S3 en `BLOBSTORE_S3_PORT`, por defecto 9000) |
| `docker compose --profile rustfs up -d` | PostgreSQL + RustFS (S3 en `BLOBSTORE_S3_PORT`, por defecto 9000) |

Activa **un solo** perfil de blobstore a la vez: los dos publican el mismo puerto S3 y el alias de red `blobstore`, de modo que el adaptador `BlobStore.S3` solo cambia de configuración (ADR-0005). El motor por defecto lo decide el spike S1 (issues 0001 y 0002).

Para parar: `docker compose --profile seaweedfs down` (o el perfil que uses). Añade `-v` para borrar también los volúmenes de datos.

## Disco externo (`/media`)

El bloque `devicecloud-server` del final de `docker-compose.yml` está **comentado**: monta `EXTERNAL_DISKS_DIR` (por defecto `/media`) del host en `/media` del contenedor con propagación `rslave`, para que los discos USB conectados en caliente aparezcan sin reiniciar (ADR-0019).

- El montaje es de **lectura y escritura**: el servidor escribe el export en el disco (`DeviceCloud-Export/...`, `.devicecloud/manifest.sqlite`, `.devicecloud/trash/`) y reconoce el disco por el marcador `DeviceCloud-Export/.devicecloud-target.json`.
- Se activa cuando exista el servicio del servidor (issue 0012) y tras validar el procedimiento en el portátil real (spike S4, issues 0007 y 0008; material en `spikes/s4-usb-docker/`).
- Requisito del host: el punto de montaje debe tener propagación `shared` (`findmnt -o TARGET,PROPAGATION /media`).

## Proxy inverso y tickets de descarga

La PWA descarga y reproduce el contenido con **tickets de descarga** que van en la ruta de `/api/content/{ticket}` (E5, [storage.md §12.4](../docs/modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)). Un ticket da acceso de lectura a un contenido mientras vive (de un solo uso para las descargas; hasta 1 h para la vista previa), así que **no debe quedar en ningún log**:

- El servidor ya redacta `/api/content/*` en sus logs y trazas.
- El proxy inverso del perfil `proxy` (Caddy, issue 0012) **no debe registrar la ruta ni la *query* de las peticiones a `/api/content/*`**: en su configuración de logs, filtrar esas peticiones o reemplazar el campo de la URI (en Caddy, un `log` con el filtro `uri` que sustituya `/api/content/*` por `/api/content/[redacted]`, o `log_skip` para esa ruta). Lo deja configurado 0012 cuando incorpore el perfil.
- Si usas otro proxy (Nginx, Traefik, el de un router), aplica la misma regla. Es una nota a ADR-0018 (exposición de red), que no se edita.

## Observabilidad

El Host (`DeviceCloud.Host`) emite trazas (ASP.NET Core y `HttpClient`) y métricas (ASP.NET Core, `HttpClient` y runtime). Todo está **apagado por defecto**: sin configuración no se conecta con ningún colector. Se configura con la sección `Observability` de `appsettings.json` o con variables de entorno (`__` como separador).

| Variable | Por defecto | Efecto |
|---|---|---|
| `Observability__Otlp__Enabled` | `false` | Activa el exportador OTLP de trazas y métricas |
| `Observability__Otlp__Endpoint` | `http://localhost:4317` | Colector. Con `HttpProtobuf` se le añade `/v1/traces` y `/v1/metrics` |
| `Observability__Otlp__Protocol` | `Grpc` | `Grpc` o `HttpProtobuf` |
| `Observability__Metrics__Prometheus__Enabled` | `false` | Activa `/metrics` (formato Prometheus) |
| `Observability__Metrics__Prometheus__Port` | `9464` | Puerto local que sirve `/metrics` |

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

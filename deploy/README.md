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

## Observabilidad

Cómo activar el exportador OTLP: pendiente del issue 0011, que lo documentará en esta página.

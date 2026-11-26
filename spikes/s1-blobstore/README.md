# Spike S1: harness de medida SeaweedFS / RustFS (issue 0001)

Proyecto de consola que arranca cada motor S3 con Testcontainers (imágenes de `deploy/docker-compose.yml`), lo valida y mide. **No forma parte de `DeviceCloud.slnx` ni de la CI.** La comparación y la decisión son del issue 0002.

## Ejecutar

```bash
# Parámetros por defecto (varios minutos): Blob grande de 512 MiB, 2.000 Blobs de 16 KiB, 20 s en reposo,
# corte con docker kill -s KILL a los 10 s de escritura (con un Blob de 1 GiB en vuelo).
dotnet run --project spikes/s1-blobstore -c Release

# Prueba rápida
dotnet run --project spikes/s1-blobstore -c Release -- --large-mib 64 --small-count 200 --idle-seconds 5 --kill-after-seconds 6

# Un solo motor, con una etiqueta fijada
dotnet run --project spikes/s1-blobstore -c Release -- --engines rustfs --image rustfs=rustfs/rustfs:<tag>

dotnet run --project spikes/s1-blobstore -c Release -- --help
```

Salida: `spikes/s1-blobstore/results/s1-<timestamp>.json` (o `--out`). Código de salida: `0` todos los motores evaluados; `2` algún motor «no evaluado» (el JSON indica `status: "not_evaluated"` y `cause`; el error también sale por stderr); `1` argumentos incorrectos.

## Qué mide

| Dato | Cómo |
|---|---|
| Versión exacta de la imagen | `docker image inspect`: id, `RepoDigests`, etiquetas y fecha de creación |
| Tiempo de arranque | desde `docker start` hasta que una escritura y una lectura por S3 funcionan |
| RAM/CPU en reposo | `docker stats` durante `--idle-seconds` |
| RAM/CPU bajo carga | `docker stats` durante el Blob grande y los pequeños (media y pico) |
| Throughput | MiB/s de subida y lectura del Blob grande; Blobs/s y MiB/s de los pequeños |
| Integridad tras corte | escrituras concurrentes + `docker kill -s KILL` + reinicio sobre el mismo volumen; se verifica que todo Blob confirmado existe y que todo objeto coincide con su hash |

Antes de medir, cada motor pasa una prueba de humo (put, exists, lectura, list, delete). Es una **prueba de humo**, no la suite de contrato (esa es `tests/Contracts`, que se ejecuta aparte con `dotnet test tests/Contracts`). Si no arranca o la prueba falla, el motor queda «no evaluado» con la causa.

Los fallos de la prueba de integridad no hacen «no evaluado» al motor: quedan en `integrity` conservando las cifras ya medidas. `restartFailed` (no rearranca tras el kill), `unreadableAfterRestart` (objetos listados que no se pueden leer; cada uno se cuenta sin abortar) y `cause` explican el resultado; las cifras que no se pudieron medir se omiten (`null`).

## Límites conocidos (para el issue 0002)

- `docker kill -s KILL` mata el proceso del motor, no la máquina: el núcleo del anfitrión y su caché de páginas sobreviven. No sustituye a un corte de corriente real en el portátil NAS.
- SeaweedFS reparte los objetos en volúmenes por contenedor S3 («colección»); con un contenedor S3 por test se queda sin volúmenes. El harness y la suite usan un único contenedor S3.
- Los datos se midieron en el entorno de desarrollo (contenedores en la misma máquina que el cliente): sirven para comparar motores entre sí, no como cifras absolutas del NAS.

# Spike S3 - Plugin Capacitor Kotlin: SAF + WorkManager + tus con 5 GB y cortes de red

Objetivo (ADR-0010, ADR-0012, handoff S3): comprobar que el motor de backup Android puede subir ~5 GB con cortes de red, y medir los límites reales de servicio en primer plano (`dataSync`, 6 h/24 h) y UIDT en Android 15+.

Issues: `issues/00-spikes/0005-...` (preparación, se ejecuta en la nube) y `issues/00-spikes/0006-...` (ejecución en dispositivo real, en local).

## Estado

- **Issue 0005 (nube): hecho.** Servidor tus de pruebas (`server/`), cliente tus simulado (`client/`), tests de integración (`tests/`) y cifras de la nube (`results/cloud-2026-12-15/`).
- **Issue 0006 (dispositivo real): pendiente.** No hay proyecto Android ni código Kotlin: el plugin `devicecloud-backup` mínimo y los adaptadores con mocks se desarrollan dentro del spike cuando el usuario lo ejecute.

Versión fijada de la biblioteca tus: **`tusdotnet` 2.13.0** (última estable; su activo `net6.0` funciona en `net10.0`), en `Directory.Packages.props`. La producción (E4, issue 0115) usa la misma versión.

## Contenido

| Fichero | Para qué | Dónde |
|---|---|---|
| `make-testdata.sh` | Genera 5 GB (1 grande + 20 medianos + 500 pequeños) y `MANIFEST.sha256` | Portátil |
| `cut-network.sh` | Corta y restablece la red del contenedor del servidor tus por ciclos, con registro | Portátil |
| `collect-android-stats.sh` | `dumpsys` de batería, jobs, servicios en primer plano y `logcat` vía adb | Portátil + móvil por USB/Wi-Fi |
| `server/` | Servidor tus de pruebas (ASP.NET Core + `tusdotnet`), `Dockerfile` | Portátil (contenedor) |
| `docker-compose.yml` | Servicio `s3-tus` y red `s3net` (los nombres que espera `cut-network.sh`) | Portátil |
| `client/` | Cliente tus simulado en consola (HTTP a mano, sin biblioteca tus): reanudación con `HEAD` + `PATCH`, cortes inyectados, métricas | Portátil / nube |
| `tests/` | Tests de integración (xUnit + Testcontainers) del servidor con el cliente simulado | Nube / portátil |
| `results/cloud-2026-12-15/` | Línea base y prueba con cortes ejecutadas en la nube | - |
| `results-template.md` | Tabla de resultados a rellenar | - |

## Servidor tus de pruebas

Imita ADR-0012 con lo mínimo: tus en `/files` con `tusdotnet` (extensiones `creation`, `expiration`, `termination`), staging en disco (`/data/staging`), y al completar **recalcula el SHA-256**: si no coincide con el `sha256` de los metadatos responde **460** (`hash_mismatch`, `Upload-Error`) y borra la subida; si coincide la mueve a `/data/store/<relpath>`. Metadatos de creación usados: `sha256` y `relpath` (sin `runId`, `size` ni `mtime`: el servidor del spike no los necesita). Solo para una LAN de confianza: **sin autenticación**.

| Endpoint | Para qué |
|---|---|
| `POST/HEAD/PATCH/DELETE /files` | Protocolo tus 1.0.0 |
| `POST /verify` | Cuerpo = contenido de `MANIFEST.sha256` (o vacío + variable `SPIKE_MANIFEST`). Vuelve a calcular el SHA-256 de lo almacenado y devuelve `{expected, ok, different, missing, extra, differentPaths}` |
| `GET /stats` | `patchRequests`, `bytesReceived` (bytes realmente recibidos en los `PATCH`), `completed`, `rejected`, `hashMilliseconds` |
| `POST /reset` | Vacía staging y almacén y pone las cifras a cero (entre pruebas) |
| `GET /health` | Disponibilidad |

Levantarlo en el portátil (el servidor se publica en el anfitrión y la imagen solo copia el resultado: no hay `restore` dentro de Docker):

```bash
dotnet publish spikes/s3-android/server -c Release -o spikes/s3-android/server/publish
docker compose -f spikes/s3-android/docker-compose.yml up -d --build   # contenedor s3-tus, red s3net, puerto 8080
curl http://localhost:8080/health
```

## Cliente tus simulado

```bash
dotnet run --project spikes/s3-android/client -c Release -- \
  --server http://localhost:8080 --dir ./testdata --reset \
  [--chunk-mib 8] [--cut-every-mib 0] [--limit-mib-s 0] [--retry-delay-s 1] [--out resultado.json]
```

Sube cada fichero con `POST` + `PATCH` por trozos (`--chunk-mib`, el `UploadChunkMaxBytes` a medir). Tras cualquier fallo de transporte hace `HEAD`, lee `Upload-Offset` y reanuda con `PATCH`. `--cut-every-mib N` aborta la conexión a mitad de un `PATCH` cada N MiB enviados (cortes inyectados, sin Docker); `--limit-mib-s` limita la velocidad para que la subida dure lo bastante para `cut-network.sh`. Informa: reanudaciones, bytes enviados por la red y **bytes retransmitidos = enviados - tamaño del conjunto**, tiempo y throughput (incluye el SHA-256 previo de cada fichero, como hará el plugin), el informe de `/verify` y `/stats`. Código de salida `2` si algún fichero fue rechazado.

## Tests de integración

```bash
dotnet test spikes/s3-android/tests -c Release
```

Publican el servidor, lo ejecutan en un contenedor `mcr.microsoft.com/dotnet/aspnet:10.0` (Testcontainers) y prueban con un conjunto reducido (~30 MiB): subida completa verificada, subida con cortes inyectados y reanudación sin corrupción, contenido alterado rechazado con 460 y no disponible, y `PATCH` con offset incorrecto (409). Están fuera de `DeviceCloud.slnx` y de la CI.

## Cifras de la nube (2026-12-15)

Entorno: contenedor en una VM de 4 vCPU y 15 GB de RAM, cliente y servidor en la misma máquina (bucle local + `docker-proxy`), disco virtual. **No es una cifra de red real**: sirve solo para saber hasta dónde llega el servidor sin móvil.

| Prueba (5 GB reales: 521 ficheros, 5,35 GB, `make-testdata.sh 5`) | Tiempo | Throughput | Reanudaciones | Retransmitido | `/verify` |
|---|---|---|---|---|---|
| Sin cortes, trozos de 8 MiB (1104 `PATCH`) | 27,6 s | 184,9 MiB/s | 0 | 0 | 521 ok, 0 distintos |
| Sin cortes, trozos de 64 MiB (588 `PATCH`) | 28,3 s | 180,4 MiB/s | 0 | 0 | 521 ok, 0 distintos |
| `cut-network.sh s3-tus s3net 10 5 15`, limitado a 20 MiB/s | 255,2 s | 20,0 MiB/s | 10 | 868.352 B | 521 ok, 0 distintos |

- El servidor aguanta ~180 MiB/s sin móvil, con ~5,4 s de SHA-256 al completar para los 5 GB (`hashMilliseconds`). Un Wi-Fi doméstico (decenas de MiB/s como mucho) quedará **muy por debajo**: si el móvil mide menos de ~100 MiB/s, el cuello de botella no es el servidor.
- Con cortes reales de `docker network disconnect`, cada corte produjo una reanudación (10 de 10), el servidor recibió 5.351.077.888 B (el cliente puso 5.351.798.784 B en la red) y no hubo corrupción. El log está en `results/cloud-2026-12-15/cut-network.log` (el cliente registra sus cifras en `cuts-20MiBs.json`).
- La repetición con 64 MiB por `PATCH` no mejora el throughput en bucle local: la diferencia de trozo solo importará en el móvil.

## Qué queda sin validar antes de 0006

Escenario «spike inconcluyente» aplicado en lo que sí lo es:

- **Cortes de red del móvil** (modo avión, cambio de Wi-Fi, IP que cambia): solo se probó el corte del contenedor y los cortes inyectados por el cliente. Con `docker network disconnect` el cliente simulado ve el fallo y reanuda; el comportamiento de OkHttp/WorkManager ante un corte a medias no está medido.
- **Throughput y límites reales de Wi-Fi**: las cifras de arriba son de bucle local.
- **Conjunto de 5 GB en el móvil** (SAF, `adb push`), batería, `dataSync` 6 h/24 h, UIDT y Doze: solo en dispositivo (issue 0006).
- **`PATCH` en curso colgado en el servidor tras un corte**: no se vio bloqueo en los 10 ciclos, pero el corte se hizo con el contenedor desconectado de la red, no con el móvil que desaparece sin cerrar el socket. Conviene vigilar `HEAD` con 409/423 en el móvil.
- **Seguridad, autenticación y `Idempotency`**: fuera del spike; el servidor real es E4 (ADR-0047).
- Ficheros de 0 bytes: el cliente simulado no los sube (E4 los trata aparte).

## Cómo medir

1. Servidor tus de pruebas accesible desde el móvil (en el portátil, Wi-Fi local), levantado como se indica arriba.
   - Móvil y portátil en la **misma red Wi-Fi** (sin aislamiento de clientes en el router).
   - IP del portátil en la LAN: `hostname -I` (Linux) o `ipconfig` (Windows); es del tipo `192.168.x.y`. El móvil usa **`http://<IP-del-portátil>:8080/files`** (puerto 8080, HTTP sin TLS). Abrir el puerto 8080/TCP en el cortafuegos del portátil.
   - Comprobar desde el móvil (navegador): `http://<IP-del-portátil>:8080/health` debe responder `ok`.
   - Android bloquea HTTP sin TLS por defecto: la app de pruebas necesita `android:usesCleartextTraffic="true"` o una `network-security-config` para esa IP (solo en el spike).
   - El cliente tus del plugin debe enviar los metadatos `sha256` y `relpath` en la creación (ver arriba).
   - Entre pruebas: `curl -X POST http://localhost:8080/reset`. Al terminar la subida: `curl -X POST --data-binary @testdata/MANIFEST.sha256 http://localhost:8080/verify` (paso 5).
2. `./make-testdata.sh ./testdata 5` y copiar al móvil (`adb push testdata /sdcard/DCTest`).
3. `./collect-android-stats.sh reset`, desenchufar el móvil, lanzar la Ejecución desde la app de pruebas.
4. Prueba sin cortes (línea base) y prueba con `./cut-network.sh <contenedor> <red> 10 20 60`.
5. `./collect-android-stats.sh dump`; verificar integridad con `POST /verify` (compara `MANIFEST.sha256` con lo almacenado) y anotar `GET /stats`.
6. Medir las cifras de la sección «Cifras que se revisan con S3» de `results-template.md` (`DeviceRefreshReuseLeeway`, `SliceMaxDuration`, `OnTimeoutStopBudget`, `MaxParallelUploads`, `UploadChunkMaxBytes`, `TokenRequestTimeout`).
7. Rellenar `results-template.md` y registrar parámetros recomendados.

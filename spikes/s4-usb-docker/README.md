# Spike S4 - Disco externo USB en Docker

Objetivo (ADR-0019, handoff S4): comprobar que el contenedor del servidor detecta **en caliente** un disco USB conectado al portátil, usando un bind mount con propagación `rslave`, y dejar documentado el procedimiento de despliegue.

Issues: `issues/00-spikes/0007-...` (parte que se ejecuta en la nube) y `issues/00-spikes/0008-...` (parte que se ejecuta en local).

## Contenido

| Fichero | Para qué | Dónde se ejecuta |
|---|---|---|
| `check-host.sh` | Muestra `findmnt -o TARGET,PROPAGATION` del punto de montaje y la información de Docker | Portátil |
| `verify-in-container.sh` | Arranca un contenedor con `bind-propagation=rslave` (lectura y escritura) y sondea `/media` mientras conectas o desconectas el disco | Portátil |
| `simulate-hotplug.sh` | Simula el hot-plug con un `tmpfs` en un directorio `shared` (sin USB) para validar el mecanismo; escribe el marcador `DeviceCloud-Export/.devicecloud-target.json` y comprueba que el contenedor puede crear, modificar y borrar un fichero visible en el host | Nube o portátil (root) |
| `results-template.md` | Tabla de resultados a rellenar | Portátil |

## Procedimiento en el portátil (resumen)

1. `./check-host.sh /media` (o `/run/media/$USER`, según la distribución). Anota la propagación: debe ser `shared` en el host. Si es `private`, `sudo mount --make-rshared /` (o del punto padre) y vuelve a comprobar.
2. En una terminal: `./verify-in-container.sh /media 180`.
3. Conecta el disco USB (con udisks2 se monta en `/media/$USER/<etiqueta>`). Comprueba que aparece en la salida. Desmóntalo (`umount` o expulsar) y comprueba que desaparece.
4. Prueba de escritura (obligatoria, prueba 6 de `results-template.md`): con el disco montado, desde el contenedor crea, modifica y borra un fichero en el disco y comprueba en el host que cada cambio persiste. Por ejemplo, con `<ruta>` = `/media/<usuario>/<etiqueta>`:
   ```bash
   docker run --rm --mount "type=bind,source=/media,target=/media,bind-propagation=rslave" alpine:3 \
     sh -c 'f=<ruta>/DeviceCloud-Export/s4-write-test.txt; mkdir -p "${f%/*}" && echo created > "$f"'
   cat <ruta>/DeviceCloud-Export/s4-write-test.txt      # en el host: created
   docker run --rm --mount "type=bind,source=/media,target=/media,bind-propagation=rslave" alpine:3 \
     sh -c 'echo modified > <ruta>/DeviceCloud-Export/s4-write-test.txt'
   cat <ruta>/DeviceCloud-Export/s4-write-test.txt      # en el host: modified
   docker run --rm --mount "type=bind,source=/media,target=/media,bind-propagation=rslave" alpine:3 \
     rm <ruta>/DeviceCloud-Export/s4-write-test.txt
   ls <ruta>/DeviceCloud-Export/                         # en el host: el fichero ya no está
   ```
   Repite tras desmontar y volver a montar el disco para confirmar que los cambios persisten en el propio disco (no solo en caché).
5. **`fsUuid`** (sección «Identidad del sistema de ficheros» de `results-template.md`): con cada disco montado (exFAT, NTFS y ext4), anota su UUID con `blkid` en el host y mira si el contenedor lo obtiene de `/proc/self/mountinfo` o de `/dev/disk/by-uuid` montado en solo lectura. De esto depende que los Destinos del servidor tengan disparo «al conectar» (U3 de E10).
6. Repite el resto de pruebas de `results-template.md` y rellénala.
7. Pasa el procedimiento final a la documentación de despliegue y deja `deploy/docker-compose.yml` con el bloque de `rslave` activo (hoy comentado).

Notas:
- El montaje de `/media` en el contenedor es de **lectura y escritura**: según ADR-0019 el servidor escribe el export en el disco (`DeviceCloud-Export/...`, `.devicecloud/manifest.sqlite`, `.devicecloud/trash/`). Un montaje `ro` no sirve.
- udisks2 monta en `/media/<usuario>/<etiqueta>`; el contenedor ve esa ruta bajo `/media`. El servidor debe recorrer los puntos de montaje `/media/*/*` y buscar en cada uno el marcador de ADR-0019 `DeviceCloud-Export/.devicecloud-target.json` (es decir, `/media/*/*/DeviceCloud-Export/.devicecloud-target.json`), no una ruta fija (ver prueba 8). Para las pruebas basta un JSON mínimo, p. ej. `{"targetId":"s4-test"}`; el formato definitivo lo fija E10.

## Resultado de la simulación en la nube

`./simulate-hotplug.sh` se ejecutó en el entorno de la sesión de Fase 0 (Docker 29.9.2, root): el `tmpfs` montado **después** de arrancar el contenedor es visible en `/media/disk1` y desaparece al desmontar. Resultado: `rslave propagation OK`. Tras pasar el montaje a lectura y escritura y usar el marcador de ADR-0019, se volvió a ejecutar (Docker 29.9.2, root): el contenedor lee `DeviceCloud-Export/.devicecloud-target.json` y crea, modifica y borra un fichero que el host ve en cada paso; resultado `rslave propagation and read-write access OK`. Esto valida el mecanismo, no el comportamiento del USB real, udisks2 ni los sistemas de ficheros exFAT/NTFS.

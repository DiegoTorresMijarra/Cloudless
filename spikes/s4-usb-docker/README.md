# Spike S4 - Disco externo USB en Docker

Objetivo (ADR-0019, handoff S4): comprobar que el contenedor del servidor detecta **en caliente** un disco USB conectado al portátil, usando un bind mount con propagación `rslave`, y dejar documentado el procedimiento de despliegue.

Issues: `issues/00-spikes/0007-...` (parte que se ejecuta en la nube) y `issues/00-spikes/0008-...` (parte que se ejecuta en local).

## Contenido

| Fichero | Para qué | Dónde se ejecuta |
|---|---|---|
| `check-host.sh` | Muestra `findmnt -o TARGET,PROPAGATION` del punto de montaje y la información de Docker | Portátil |
| `verify-in-container.sh` | Arranca un contenedor con `bind-propagation=rslave` y sondea `/media` mientras conectas o desconectas el disco | Portátil |
| `simulate-hotplug.sh` | Simula el hot-plug con un `tmpfs` en un directorio `shared` (sin USB) para validar el mecanismo | Nube o portátil (root) |
| `results-template.md` | Tabla de resultados a rellenar | Portátil |

## Procedimiento en el portátil (resumen)

1. `./check-host.sh /media` (o `/run/media/$USER`, según la distribución). Anota la propagación: debe ser `shared` en el host. Si es `private`, `sudo mount --make-rshared /` (o del punto padre) y vuelve a comprobar.
2. En una terminal: `./verify-in-container.sh /media 180`.
3. Conecta el disco USB (con udisks2 se monta en `/media/$USER/<etiqueta>`). Comprueba que aparece en la salida. Desmóntalo (`umount` o expulsar) y comprueba que desaparece.
4. Repite las pruebas de `results-template.md` y rellénala.
5. Pasa el procedimiento final a la documentación de despliegue y deja `deploy/docker-compose.yml` con el bloque de `rslave` activo (hoy comentado).

Nota: udisks2 monta en `/media/<usuario>/<etiqueta>`; el contenedor ve esa ruta bajo `/media`. El servidor debe buscar el marcador `.devicecloud-disk` recorriendo `/media/*/*`, no una ruta fija (ver prueba 8).

## Resultado de la simulación en la nube

`./simulate-hotplug.sh` se ejecutó en el entorno de la sesión de Fase 0 (Docker 29.9.2, root): el `tmpfs` montado **después** de arrancar el contenedor es visible en `/media/disk1` y desaparece al desmontar. Resultado: `rslave propagation OK`. Esto valida el mecanismo, no el comportamiento del USB real, udisks2 ni los sistemas de ficheros exFAT/NTFS.

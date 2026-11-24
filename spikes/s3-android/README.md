# Spike S3 - Plugin Capacitor Kotlin: SAF + WorkManager + tus con 5 GB y cortes de red

Objetivo (ADR-0010, ADR-0012, handoff S3): comprobar que el motor de backup Android puede subir ~5 GB con cortes de red, y medir los límites reales de servicio en primer plano (`dataSync`, 6 h/24 h) y UIDT en Android 15+.

Issues: `issues/00-spikes/0005-...` (preparación, se ejecuta en la nube) y `issues/00-spikes/0006-...` (ejecución en dispositivo real, en local).

## Estado

En la Fase 0 **solo** se prepara el material de medida. No hay proyecto Android ni código Kotlin: el plugin `devicecloud-backup` mínimo y los adaptadores con mocks se desarrollan dentro del spike cuando el usuario lo ejecute.

## Contenido

| Fichero | Para qué | Dónde |
|---|---|---|
| `make-testdata.sh` | Genera 5 GB (1 grande + 20 medianos + 500 pequeños) y `MANIFEST.sha256` | Portátil |
| `cut-network.sh` | Corta y restablece la red del contenedor del servidor tus por ciclos, con registro | Portátil |
| `collect-android-stats.sh` | `dumpsys` de batería, jobs, servicios en primer plano y `logcat` vía adb | Portátil + móvil por USB/Wi-Fi |
| `results-template.md` | Tabla de resultados a rellenar | - |

## Cómo medir

1. Servidor tus de pruebas accesible desde el móvil (en el portátil, Wi-Fi local). Se levanta en el issue 0005.
2. `./make-testdata.sh ./testdata 5` y copiar al móvil (`adb push testdata /sdcard/DCTest`).
3. `./collect-android-stats.sh reset`, desenchufar el móvil, lanzar la Ejecución desde la app de pruebas.
4. Prueba sin cortes (línea base) y prueba con `./cut-network.sh <contenedor> <red> 10 20 60`.
5. `./collect-android-stats.sh dump`; verificar integridad comparando `MANIFEST.sha256` con los hashes del servidor.
6. Medir las cifras de la sección «Cifras que se revisan con S3» de `results-template.md` (`DeviceRefreshReuseLeeway`, `SliceMaxDuration`, `OnTimeoutStopBudget`, `MaxParallelUploads`, `UploadChunkMaxBytes`, `TokenRequestTimeout`).
7. Rellenar `results-template.md` y registrar parámetros recomendados.

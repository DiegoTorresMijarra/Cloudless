# S3 - Resultados (rellenar en el dispositivo real)

| Campo | Valor |
|---|---|
| Fecha | |
| Dispositivo / versión de Android / nivel de API | |
| Conjunto de datos | 5 GB: 1 fichero grande + 20 medianos + 500 pequeños (`make-testdata.sh`) |
| Red | Wi-Fi 2,4/5 GHz, router: |
| Servidor tus (versión de tusdotnet, almacenamiento de staging) | tusdotnet 2.13.0 (`server/`), staging en disco del contenedor; ver el README |
| Restricciones de WorkManager | Solo Wi-Fi: si / no; Cargando: si / no |

## Subida de 5 GB con cortes de red
| Métrica | Sin cortes | Con cortes (`cut-network.sh`) |
|---|---|---|
| Tiempo total | | |
| Throughput medio (MB/s) | | |
| Número de cortes provocados | 0 | |
| Reintentos / reanudaciones (PATCH tras HEAD) | | |
| Bytes retransmitidos | | |
| Ficheros con hash distinto (`MANIFEST.sha256` contra el servidor) | | |
| Batería consumida (%, `collect-android-stats.sh dump`) | | |

## Límites de Android 15 (ADR-0010)
| Prueba | Resultado |
|---|---|
| FGS `dataSync`: ¿se llega al límite de 6 h/24 h? ¿qué callback `onTimeout` se recibe y cuánto tarda? | |
| UIDT (`setUserInitiated(true)`) para la primera copia manual: ¿sobrevive a Doze y a la app en segundo plano? | |
| WorkManager periódico (15 min) con restricciones: ¿se ejecuta con la pantalla apagada y en Doze? | |
| Matar la app a mitad de subida: ¿reanuda sin repetir lo subido? | |
| Optimización de batería activada / desactivada | |

## Cifras que se revisan con S3
Valor medido y valor recomendado para cada propuesta local de E4, E6 y E7 (auditoría de coherencia, 2026-11-24). Los valores por defecto son los de la especificación; 0258 aplica lo que se anote aquí.

| Cifra (dónde vive) | Por defecto | Qué medir | Medido | Recomendado |
|---|---|---|---|---|
| `DeviceRefreshReuseLeeway` (servidor, identity.md §6.5; Q33) | 10 s | Tiempo máximo entre enviar el refresh y poder guardar el nuevo tras matar el proceso o cortar la red; si el reintento con el mismo refresh dentro de la gracia siempre se acepta y fuera siempre se rechaza | | |
| `TokenRequestTimeout` (motor, app-android.md §8.3) | 4 s | Latencia de `/connect/token` en la red real y cuántas respuestas llegan tarde con cortes | | |
| `SliceMaxDuration` (motor, app-android.md §7) | 8 min | Duración de un tramo de WorkManager antes de que el sistema lo pare (con y sin optimización de batería) | | |
| `OnTimeoutStopBudget` (motor) | 5 s | Tiempo real que concede `onTimeout` de `dataSync` hasta que el sistema mata el servicio, y si basta para cerrar el `PATCH` en curso | | |
| `MaxParallelUploads` (motor) | 2 | Throughput y batería con 1, 2 y 4 subidas en paralelo; cuántas aguanta el servidor con `MaxConcurrentPatchesPerDevice` (4) | | |
| `UploadChunkMaxBytes` (motor) y tamaño de `PATCH` (`MaxPatchBytes`, servidor) | 8 MiB / 64 MiB | Bytes retransmitidos por corte y throughput con trozos de 1, 4, 8 y 16 MiB | | |
| `TusRequestsPerMinute` (servidor, 600) | 600 | Peticiones por minuto que genera el motor sin contar los `PATCH`; si algún corte lo supera | | |

## Parámetros recomendados
- Tamaño de lote (ficheros por Ejecución / bytes por trabajo):
- Tamaño de chunk tus:
- Restricciones recomendadas:
- Estrategia de reanudación:

## Conclusión (viable / viable con condiciones / no viable)

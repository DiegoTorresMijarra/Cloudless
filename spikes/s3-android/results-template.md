# S3 - Resultados (rellenar en el dispositivo real)

| Campo | Valor |
|---|---|
| Fecha | |
| Dispositivo / versión de Android / nivel de API | |
| Conjunto de datos | 5 GB: 1 fichero grande + 20 medianos + 500 pequeños (`make-testdata.sh`) |
| Red | Wi-Fi 2,4/5 GHz, router: |
| Servidor tus (versión de tusdotnet, almacenamiento de staging) | |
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

## Parámetros recomendados
- Tamaño de lote (ficheros por Ejecución / bytes por trabajo):
- Tamaño de chunk tus:
- Restricciones recomendadas:
- Estrategia de reanudación:

## Conclusión (viable / viable con condiciones / no viable)

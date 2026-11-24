---
id: 0006
titulo: Medir la subida de 5 GB con cortes y los límites de Android 15 en un dispositivo real (se ejecuta en local)
epica: Spikes previos (S3 Android)
tipo: spike
tamaño: M
adrs: [ADR-0010, ADR-0012]
depende_de: [0005]
estado: pendiente
---

## Contexto
Los límites de servicios en primer plano `dataSync` (6 h/24 h en Android 15+), UIDT, Doze y WorkManager solo se observan en hardware real. **Este issue lo ejecuta el usuario** en su móvil y su portátil; el agente en la nube solo prepara el código y las instrucciones.

## Alcance (se ejecuta en local)
- Crear el proyecto Android/Capacitor de pruebas con el plugin Kotlin `devicecloud-backup` mínimo: selección de carpeta con SAF (permiso persistente), hashing SHA-256 en streaming, cliente tus con reanudación, WorkManager con restricciones configurables y servicio en primer plano `dataSync`. Los adaptadores con mocks (SAF/WorkManager para tests unitarios) se desarrollan aquí.
- Ejecutar en el dispositivo real, siguiendo `spikes/s3-android/README.md`:
  1. Línea base sin cortes: 5 GB, tiempo, throughput, batería.
  2. Con cortes de red (`cut-network.sh` en el servidor y modo avión manual en el móvil): reintentos, bytes retransmitidos, integridad.
  3. Límite de FGS `dataSync` y callback `onTimeout` en Android 15+; UIDT para la primera copia manual; WorkManager periódico en Doze.
  4. Matar la app a mitad de subida y reanudar.
- Medir con `collect-android-stats.sh` y `adb`.
- Medir también las cifras de la sección «Cifras que se revisan con S3» de la plantilla: `DeviceRefreshReuseLeeway`, `SliceMaxDuration`, `OnTimeoutStopBudget`, `MaxParallelUploads`, `UploadChunkMaxBytes` y `TokenRequestTimeout` (más `TusRequestsPerMinute`), que 0258 aplica.
- Rellenar `spikes/s3-android/results-template.md` (copiarlo como `results-<fecha>.md`) y redactar `docs/research/07-spike-s3-android.md` con parámetros recomendados (tamaño de lote, restricciones, estrategia de reanudación) para ADR-0010 y E7.

## Fuera de alcance
- Motor de backup completo, índice local en SQLite, UI en Angular, firma y actualización del APK (E7).

## Criterios de aceptación
```gherkin
Escenario: subida de 5 GB con cortes y resultado íntegro
  Dado el servidor tus del issue 0005, el conjunto de 5 GB en el móvil y cortes de red provocados
  Cuando la Ejecución termina
  Entonces todos los ficheros tienen el hash esperado, y la tabla de resultados incluye tiempo, reintentos, bytes retransmitidos y batería

Escenario: límite de servicio en primer plano
  Dado una subida mayor que el límite de dataSync del dispositivo con Android 15+
  Cuando el sistema llama a onTimeout
  Entonces se registra cuándo ocurre y si la subida se reanuda sola (WorkManager o UIDT) sin repetir lo ya subido

Escenario: app terminada a mitad de subida
  Dado una subida al 50 %
  Cuando se mata la app y se reabre o WorkManager la relanza
  Entonces la subida continúa desde el offset confirmado por el servidor

Escenario: spike fallido o inconcluyente
  Dado que el dispositivo no es Android 15+, el fabricante mata el servicio de forma agresiva o la medida no es reproducible
  Cuando se redacta la conclusión
  Entonces se documenta el modelo, la versión y las condiciones, el resultado se marca "inconcluyente" con qué repetir, y se añade una pregunta abierta en 04-handoff sin modificar ADR-0010
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio / Aplicación (Kotlin) | Lógica de reanudación y lotes con adaptadores mock de SAF y WorkManager |
| Manual | Todas las medidas en dispositivo real |

## Notas de diseño
- La plantilla de resultados admite varios dispositivos; se recomienda al menos uno con Android 15+.
- Medir con y sin optimización de batería del sistema para la app.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

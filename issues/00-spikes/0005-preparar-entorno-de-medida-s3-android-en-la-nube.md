---
id: 0005
titulo: Preparar el servidor tus de pruebas y el material de medida del spike S3 (se ejecuta en la nube)
epica: Spikes previos (S3 Android)
tipo: spike
tamaño: M
adrs: [ADR-0010, ADR-0012]
depende_de: []
estado: pendiente
---

## Contexto
El spike S3 (plugin Capacitor Kotlin con SAF + WorkManager + tus, 5 GB con cortes de red) solo puede medirse en un dispositivo real (issue 0006). Esta parte, ejecutable en la nube, deja listo todo lo que no necesita el móvil. En la Fase 0 ya existen scripts y plantilla en `spikes/s3-android/`; aquí se construye el servidor de pruebas y se valida con un cliente tus simulado.

## Alcance (se ejecuta en la nube)
- Servidor tus de pruebas en `spikes/s3-android/server/`: ASP.NET Core con `tusdotnet` (versión exacta registrada), verificación de SHA-256 al completar según ADR-0012, almacenamiento de staging en disco, endpoint `/verify` que compara con `MANIFEST.sha256`, Dockerfile y servicio de compose propio del spike.
- Cliente tus de prueba (script o consola .NET) que simula el comportamiento del plugin: subida de 5 GB (usa `make-testdata.sh`), reanudación tras corte mediante HEAD + PATCH, métricas de reintentos y bytes retransmitidos.
- Validar `cut-network.sh` contra este servidor: los cortes de red provocan reanudaciones y no corrupción.
- Completar la guía de medida en `spikes/s3-android/README.md` con la IP y el puerto que usará el móvil (Wi-Fi local del portátil).
- Obtener una línea base del servidor (throughput máximo sin móvil) para distinguir el cuello de botella en el issue 0006.

## Fuera de alcance
- Proyecto Android y código Kotlin: el plugin mínimo, los adaptadores con mocks de SAF/WorkManager y el cliente tus Kotlin se desarrollan dentro del spike cuando el usuario lo ejecute (issue 0006).
- Medidas de batería y límites de Android 15 (solo posibles en el dispositivo).

## Criterios de aceptación
```gherkin
Escenario: subida completa verificada
  Dado el servidor tus de pruebas y 5 GB generados con make-testdata.sh
  Cuando el cliente simulado sube todo el conjunto sin cortes
  Entonces /verify informa 0 ficheros con hash distinto y el tiempo y throughput quedan registrados

Escenario: reanudación tras cortes de red
  Dado una subida en curso y cut-network.sh ejecutándose con 10 ciclos
  Cuando el cliente simulado reintenta tras cada corte
  Entonces la subida termina, /verify informa 0 diferencias y se registra el número de reanudaciones y los bytes retransmitidos

Escenario: subida corrupta rechazada
  Dado un fichero cuyo contenido se altera durante la subida
  Cuando el servidor recalcula el SHA-256 al completar
  Entonces rechaza la subida y no la deja disponible como Blob

Escenario: spike fallido o inconcluyente
  Dado que el entorno de la nube no permite generar 5 GB o provocar cortes (límite de disco, sin permiso para docker network)
  Cuando se ejecuta la preparación
  Entonces se documenta el límite, se valida con un conjunto reducido (p. ej. 500 MB) y se marca en el README qué queda sin validar antes del issue 0006
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Servidor tus + cliente simulado con Testcontainers (feliz, corte, hash incorrecto) |
| Manual | Ejecución de `cut-network.sh` y registro del log |

## Notas de diseño
- El servidor del spike no forma parte de la solución de producción; el servidor real implementa ADR-0012 en E4.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

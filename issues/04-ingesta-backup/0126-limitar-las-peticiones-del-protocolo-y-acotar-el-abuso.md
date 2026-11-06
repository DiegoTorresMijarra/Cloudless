---
id: 0126
titulo: Limitar las peticiones del protocolo por Dispositivo y verificar los límites de abuso
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0013, ADR-0018]
depende_de: [0112, 0115]
estado: pendiente
---

## Contexto
Decisiones del usuario (propuestas locales configurables): lote de manifiesto de 1000 entradas y 1 MiB; ruta de 1024 caracteres y 64 niveles; plan de 200 000 entradas; **60 peticiones de protocolo por minuto por Dispositivo**; 10 Ejecuciones abiertas por Dispositivo al día. Las peticiones tus no cuentan para las 60 por minuto (con muchos ficheros pequeños ese límite haría impracticable la primera copia), pero tienen un límite **aparte** de 600 por minuto por Dispositivo que no cuenta los `PATCH`, acotados por las 4 subidas simultáneas (decisión del usuario en [Q76](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; la cifra de 600 se revisa con S3 en 0132). Ver [backup.md §9](../../docs/modules/backup.md#9-ajustes) y [§10](../../docs/modules/backup.md#10-seguridad).

## Alcance
- Limitador de ASP.NET Core (incluido en el framework) en `DeviceCloud.Api` para los endpoints `/api/backup/*` llamados con una Sesión `Device`, particionado por `DeviceId` y aplicado **después** de autenticar: `ProtocolRequestsPerMinute`; `429 rate_limited` con `Retry-After`.
- Límite aparte para `/uploads` (tus, salvo `PATCH`) y `/api/uploads/*`: `TusRequestsPerMinute` (600) por `DeviceId`; `429 rate_limited` con `Retry-After`.
- Prueba conjunta de los límites de 0111, 0112 y 0115 con ajustes reducidos.

## Fuera de alcance
- Límites de login de E1 (identity.md §9). Revisión de las cifras con S3 (0132).

## Criterios de aceptación
```gherkin
Escenario: límite por Dispositivo
  Dado ProtocolRequestsPerMinute 60 y el "Móvil"
  Cuando hace 61 peticiones a GET /api/backup/device/jobs en un minuto
  Entonces la 61 responde 429 rate_limited con Retry-After

Escenario: un Dispositivo no agota el límite de otro
  Dado el "Móvil" limitado
  Cuando el "PC" de "lucia" llama a GET /api/backup/device/jobs
  Entonces responde 200

Escenario: tus no cuenta para el límite del protocolo (Q76)
  Dado el "Móvil" con 60 peticiones de protocolo en el último minuto
  Cuando envía un PATCH a una subida suya
  Entonces responde 204

Escenario: error, límites del plan
  Dado PlanMaxEntries 2000, PathMaxSegments 64 y PathMaxChars 1024
  Cuando el agente envía un tercer lote de 1000 entradas, una ruta de 65 niveles y otra de 1025 caracteres
  Entonces el lote responde 413 plan_too_large y las rutas quedan con error invalid_path

Escenario: permiso denegado antes del limitador
  Dado un Token de "lucia"
  Cuando llama a POST /api/backup/runs
  Entonces responde 403 device_session_required y no consume el cupo de ningún Dispositivo

Escenario: límite aparte de tus (Q76)
  Dado TusRequestsPerMinute 600 y el "Móvil"
  Cuando hace 601 creaciones POST /uploads en un minuto
  Entonces la 601 responde 429 rate_limited, y un PATCH a una subida suya sigue respondiendo 204
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Limitador con `WebApplicationFactory` y reloj controlado; límites de abuso con ajustes reducidos |

## Notas de diseño
- Alcance de los límites (Q76, resuelta): las 60 por minuto cubren `/api/backup/*`; tus y `/api/uploads/*` tienen su límite de 600 por minuto sin contar los `PATCH`. Las dos cifras son configurables.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

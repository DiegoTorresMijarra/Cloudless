---
id: 0132
titulo: Revisar los límites de tus y staging con el resultado del spike S3
epica: E4 Ingesta y protocolo de backup
tipo: chore
tamaño: S
adrs: [ADR-0010, ADR-0012]
depende_de: [0006, 0126]
estado: pendiente
---

## Contexto
Decisión del usuario: los límites de tus (fichero de 10 GiB, `PATCH` de 64 MiB, caducidad a las 24 h, 4 subidas simultáneas por Dispositivo, staging con 5 GiB libres) son **propuestas locales a revisar con S3**. Lo mismo las cifras que el usuario confirmó en [Q76](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (600 peticiones tus por minuto y Dispositivo, sin contar los `PATCH`) y en [Q77](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (8 subidas abiertas y 20 GiB de staging por Dispositivo): su alcance está decidido y la cifra se revisa aquí. El spike 0006 (lo ejecuta el usuario en un Android real) mide la subida de 5 GB con cortes y recomienda tamaño de lote, restricciones y reanudación. La hoja de ruta hace depender E4 de S3 para estos parámetros; el resto de E4 no lo necesita. Ver [ingest.md §8](../../docs/modules/ingest.md#8-ajustes) y [backup.md §9](../../docs/modules/backup.md#9-ajustes).

## Alcance
- Comparar las recomendaciones de `docs/research/07-spike-s3-android.md` (0006) con los ajustes de Ingest y Backup.
- Cambiar los valores por defecto que la medición contradiga (configuración, documentos de módulo y `GET /api/backup/protocol`), sin cambiar el protocolo. Si hace falta cambiar el protocolo, se sube su versión (protocolo-backup.md §2).
- Decidir con el usuario si el staging en S3 multipart (opción de ADR-0012) hace falta; si sí, pregunta abierta y, si se aprueba, ADR nuevo que complemente a ADR-0012.
- Ajustar los tests de 0115 y 0126 a los valores nuevos.

## Fuera de alcance
- Implementar un adaptador de staging en S3 (solo si el usuario lo aprueba, en otro issue).

## Criterios de aceptación
```gherkin
Escenario: valores revisados
  Dado el informe de 0006 con un tamaño de trozo recomendado de 8 MiB y 2 subidas simultáneas en Android
  Cuando se revisan los ajustes
  Entonces MaxPatchBytes sigue admitiendo trozos de 8 MiB, MaxConcurrentPatchesPerDevice se ajusta si el informe lo pide, y GET /api/backup/protocol devuelve los valores nuevos

Escenario: error, el spike no concluye
  Dado un informe de 0006 sin medición válida
  Cuando se revisan los ajustes
  Entonces los valores siguen como propuesta local y se registra una pregunta abierta con lo que falta medir

Escenario: permiso denegado, el límite revisado se aplica
  Dado el nuevo MaxConcurrentPatchesPerDevice
  Cuando un Dispositivo supera ese número de PATCH simultáneos
  Entonces recibe 429 too_many_uploads
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Tests de límites de 0115 y 0126 con los valores revisados |

## Notas de diseño
- Este issue no bloquea ningún otro de E4: los valores son configurables y los agentes los leen de `GET /api/backup/protocol`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

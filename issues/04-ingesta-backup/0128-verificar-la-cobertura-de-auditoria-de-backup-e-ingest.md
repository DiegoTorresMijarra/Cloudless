---
id: 0128
titulo: Verificar la cobertura de auditoría de Backup e Ingest y medir su volumen
epica: E4 Ingesta y protocolo de backup
tipo: test
tamaño: S
adrs: [ADR-0007, ADR-0013, ADR-0017]
depende_de: [0090, 0121, 0122, 0123, 0127]
estado: pendiente
---

## Contexto
Decisión del usuario: auditoría de cada Versión ([Q43](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)) más el inicio y el fin de cada Ejecución. Q43 dejaba a E4 un resumen por Ejecución «si el volumen lo exige, con mediciones». Este issue comprueba que cada acción del catálogo se emite con los datos correctos y sin datos sensibles, y mide el volumen de una primera copia grande. Ver [backup.md §8.2](../../docs/modules/backup.md#82-catálogo-de-auditoría-de-e4-backup) e [ingest.md §7.4](../../docs/modules/ingest.md#74-auditoría).

## Alcance
- Test de cobertura: cada constante de `BackupAuditActions` e `IngestAuditActions` tiene al menos un test que la provoca y comprueba principal, resultado y `Details`.
- Ninguna entrada contiene `ClientPath`, contenido, hashes de ficheros, tokens ni códigos.
- Las denegaciones (`backup.access.denied`, `ingest.access.denied`, `ingest.upload.hash_mismatch`, `ingest.upload.metadata_mismatch`) se agregan con el mecanismo de E3 (0089).
- Medición: una Ejecución de 10 000 ficheros nuevos genera 10 000 `storage.version.created`, un `backup.run.started` y un `backup.run.finished`; se anotan el número de filas y el tamaño en el PR para decidir si hace falta agregar por Ejecución (Q43).

## Fuera de alcance
- Cambiar la granularidad de la auditoría por Versión (solo con una decisión nueva del usuario).

## Criterios de aceptación
```gherkin
Escenario: catálogo completo
  Dado el catálogo BackupAuditActions e IngestAuditActions
  Cuando se ejecuta la suite de cobertura
  Entonces cada acción tiene un test que la emite con su principal y su resultado

Escenario: inicio y fin de una Ejecución
  Dado una Ejecución completada por el "Móvil"
  Cuando el superadmin consulta GET /api/admin/audit?action=backup.*
  Entonces hay un backup.run.started y un backup.run.finished con estado y stats, y una storage.version.created por Versión

Escenario: sin datos sensibles
  Dado un Job con clientPath "/home/lucia/Fotos" y una Ejecución con 3 errores
  Cuando se recorren todas las entradas de auditoría generadas
  Entonces ninguna contiene "/home/lucia" ni ningún hash sha256 de fichero

Escenario: error, denegaciones agregadas
  Dado el "Móvil" que pide 50 veces una Ejecución del "PC" en un minuto
  Cuando se consulta la auditoría
  Entonces hay una entrada backup.access.denied agregada con contador 50

Escenario: permiso denegado al consultar la auditoría
  Dado "lucia" con rol user
  Cuando llama a GET /api/admin/audit
  Entonces responde 403 según 0090
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Suite de cobertura de auditoría y medición de volumen (marcada para ejecutarse a mano con `DC_RUN_PERFORMANCE=1`, como 0094) |

## Notas de diseño
- Las cifras medidas van al PR y a la fila de Q43 del handoff, sin cambiar la decisión.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

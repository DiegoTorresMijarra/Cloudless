# ADR-0026: `link` solo con prueba de posesión

- Estado: Aceptado
- Fecha: 2026-11-06
- Complementa a [ADR-0004](0004-versionado-en-dominio-cas.md) y a [ADR-0013](0013-motor-backup-incremental.md) (no los sustituye ni cambia su decisión)

## Contexto y problema
[ADR-0004](0004-versionado-en-dominio-cas.md) guarda el contenido una vez por hash y cuenta entre sus consecuencias la «deduplicación entre dispositivos y usuarios». [ADR-0013](0013-motor-backup-incremental.md) fija el manifiesto por lotes en el que el servidor responde `unchanged`, `link` o `upload`, y dice que `link` «evita transferencias por deduplicación entre dispositivos». La [arquitectura §5.1](../research/03-arquitectura-propuesta.md#51-backup-incremental-dispositivo--servidor) ponía como ejemplo de `link` un Blob «subido desde otro dispositivo», sin decir de qué usuario.

Si el servidor concede `link` a cualquiera que conozca el hash, un Dispositivo puede:
- saber si **otro usuario** tiene un fichero concreto (la respuesta es `link` en lugar de `upload`), y
- **obtener su contenido**: con `link` se crea una Versión propia que referencia ese Blob y después se descarga.

Es la pregunta [Q71](../research/04-handoff-especificador.md#preguntas-abiertas), que el usuario ha resuelto (2026-11-06).

## Opciones consideradas
- **A.** `link` entre todos los usuarios: menos tráfico, con el riesgo descrito.
- **B. `link` solo con prueba de posesión**: el servidor responde `link` solo si el usuario del Dispositivo ya tiene alguna Versión con ese Blob; si no, `upload`.

## Decisión
**Opción B.**
- `link` se concede si el Blob está disponible **y** existe alguna Versión con ese Blob subida por el usuario del Dispositivo (actual, anterior o en la papelera). En otro caso la entrada es `upload`.
- La respuesta del manifiesto solo depende de las Versiones del propio usuario y de su `DeviceRoot`, de modo que no revela qué tienen otros usuarios.
- El **almacenamiento sigue deduplicando entre usuarios**: si los bytes subidos ya existen, el Blob no se guarda dos veces (`StoreBlobAsync` devuelve `AlreadyPresent`). Lo único que cambia es que, entre usuarios distintos, los bytes se transfieren.
- La deduplicación de transferencias entre los Dispositivos de un mismo usuario (el caso de ADR-0013) se mantiene.

## Consecuencias
- Positivas:
  - Conocer un hash no da acceso al contenido de otro usuario ni revela si lo tiene.
  - El ahorro de espacio de ADR-0004 se conserva entero.
- Negativas:
  - Dos usuarios con el mismo fichero lo transfieren los dos (más tráfico en la primera copia de, por ejemplo, fotos compartidas en familia).
  - La consulta de la prueba de posesión necesita un índice (`BlobHash`, usuario) sobre las Versiones.
- Implementación: [backup.md §2.4](../modules/backup.md#24-plan-lotes-y-entradas), [storage.md §3.3](../modules/storage.md#33-fachadas-públicas-devicecloudstoragecontracts) e issues [0103](../../issues/04-ingesta-backup/0103-consultar-rutas-enlazar-con-prueba-de-posesion-y-acotar-la-papelera.md) y [0112](../../issues/04-ingesta-backup/0112-clasificar-lotes-de-manifiesto-de-forma-idempotente.md).

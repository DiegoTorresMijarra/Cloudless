---
id: 0285
titulo: Crear las tools write_file y restore_version con cuota, D5, reglas de conflicto y confirmación si se pierde historial
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0004, ADR-0021, ADR-0036]
depende_de: [0058, 0145, 0284]
estado: pendiente
---

## Contexto
Decisión del usuario: `write_file` crea un fichero o una Versión nueva con el contenido en la petición, hasta 10 MiB (propuesta local), con `write`, cuota, D5 y las reglas de conflicto de E2/E5. Reemplazar sin versionado pierde la Versión actual: se confirma en dos capas **(decisión local)**. Revisión del PR #18, decisiones del usuario (2026-11-11): **U2**, si `write_file` o `restore_version` harían que la retención expulsara alguna Versión, confirmación en dos capas con `affectedVersions`; **U4**, `write_file` prohibido dentro de un `DeviceRoot`. `restore_version` se mueve aquí desde 0281. Ver [mcp.md §5.1 y §6.3](../../docs/modules/mcp.md#63-write_file-decisión-del-usuario) y [storage.md §14.1](../../docs/modules/storage.md#141-casos-de-uso-para-mcp).

## Alcance
- Caso de uso `WriteInlineFile` en Storage (SHA-256 en memoria, `StoreBlob`, `CommitVersion` con `NamePolicy` y `MakeCurrent = true` en `AddVersion`, cuota sin reserva, `ConfirmationRequired` con `affectedVersions` si reemplaza sin versionado o expulsa Versiones, comprobado otra vez bajo el bloqueo del `File`; `409 device_root_read_only_for_ai` bajo un `DeviceRoot`).
- Caso de uso `PreviewRestoreVersion` (cálculo de expulsión de U2) y tool `restore_version(nodeId, versionId)` con las dos capas cuando `affectedVersions > 0`.
- Operaciones aprobables `storage.write_inline_file` y `storage.restore_version` (`TwoLayer`). Para `write_file`, el contenido se guarda con `StoreBlob` al pedirla y la solicitud solo lleva `{sha256, size}`; como mucho 2 escrituras pendientes por credencial (`write_too_many_pending`); el detalle muestra tamaño, SHA-256 y un fragmento saneado de hasta 500 caracteres si es texto (N9). El nombre de un fichero nuevo va en `aiText` (N5).
- Tool `write_file(parentId, name, content, encoding, onConflict)` con `onConflict` `fail` (por defecto), `keep_both` o `new_version`; `Mcp:WriteFile:MaxBytes` (10 MiB decodificados); clase de coste «cara» y presupuesto de 0266.
- Necesita la ejecución de 0300 (excepción de orden, ver 0272).

## Fuera de alcance
- Subidas grandes por tus (siguen en la PWA y los agentes).

## Criterios de aceptación
```gherkin
Escenario: crear un fichero de texto
  Dado un Token con [read, write] sobre "Casa/Docs"
  Cuando llama a write_file con name "resumen.md", encoding utf8 y 3 KiB de texto
  Entonces se crea "resumen.md" con una Versión cuyo hash es el del contenido, autor el Token, y se audita storage.version.created

Escenario: nombre existente con fail
  Dado "resumen.md" ya existe
  Cuando llama a write_file con onConflict fail
  Entonces devuelve name_conflict y no cambia nada

Escenario: mantener ambos
  Cuando llama con onConflict keep_both
  Entonces se crea "resumen (1).md" y la respuesta trae finalName

Escenario: nueva Versión con versionado
  Dado "resumen.md" en un Espacio con versionado
  Cuando llama con onConflict new_version
  Entonces se crea una Versión actual nueva sin pedir confirmación y la anterior se conserva

Escenario: nueva Versión sin write sobre el fichero (D5)
  Dado una ACE de la propietaria que deniega write a "ana" sobre "resumen.md" y write sobre la carpeta
  Y una Sesión OAuthClient de "ana" con concesión [Casa/Docs] y [read, write]
  Cuando llama con onConflict new_version
  Entonces devuelve node_action_denied

Escenario: nueva Versión que expulsaría historial
  Dado "notas.txt" con la política MaxVersions 3, ya con 3 Versiones no actuales, un cliente con MRTR y un Token con RequireOutOfBandApproval false
  Cuando llama a write_file con onConflict new_version
  Entonces recibe input_required con «Se perderá 1 Versión anterior de «notas.txt»» y affectedVersions 1, y sin confirmar no se guarda nada

Escenario: restaurar una Versión que expulsaría historial
  Dado el mismo "notas.txt"
  Cuando llama a restore_version con una Versión anterior
  Entonces recibe input_required con affectedVersions 1 y solo al confirmar se crea la Versión actual nueva

Escenario: restaurar sin perder historial
  Dado "informe.txt" con 2 Versiones no actuales y MaxVersions 10, y un Token con [read, history, restore]
  Cuando llama a restore_version con la anterior
  Entonces se crea la Versión actual nueva sin pedir confirmación

Escenario: escribir dentro de un DeviceRoot
  Dado un Token con [read, write] sobre "Casa", donde está el DeviceRoot "Portátil"
  Cuando llama a write_file con parentId "Casa/Portátil/Documentos"
  Entonces devuelve device_root_read_only_for_ai y no guarda ningún Blob

Escenario: contenido pendiente de aprobación
  Dado un cliente sin MRTR y "config.txt" sin versionado
  Cuando llama a write_file con new_version y 2 KiB de texto
  Entonces la solicitud guarda solo sha256 y size en sus parámetros, el Blob existe en el almacén y el detalle de la bandeja muestra tamaño, SHA-256 y un fragmento saneado

Escenario: demasiadas escrituras pendientes
  Dado 2 escrituras pendientes de aprobación del mismo Token
  Cuando pide una tercera que necesita aprobación
  Entonces devuelve write_too_many_pending

Escenario: reemplazo sin versionado
  Dado "config.txt" en una carpeta con el versionado desactivado, un cliente con MRTR y un Token con RequireOutOfBandApproval false
  Cuando llama con onConflict new_version
  Entonces recibe input_required con «Sustituir el contenido de «config.txt»: la carpeta no guarda Versiones y el contenido actual se perderá» y solo al confirmar se reemplaza

Escenario: reemplazo sin versionado y sin MRTR
  Dado un cliente sin MRTR
  Cuando llama igual
  Entonces recibe approval_required y nada cambia hasta que "ana" lo aprueba

Escenario: cuota
  Dado la cuota del usuario a 1 KiB de llenarse
  Cuando escribe 2 KiB
  Entonces devuelve quota_exceeded con scope user y no se crea nada

Escenario: demasiado grande o mal codificado
  Cuando envía 11 MiB decodificados, o base64 inválido
  Entonces devuelve content_too_large o invalid_content sin guardar ningún Blob

Escenario: carpeta en la papelera
  Cuando escribe en una carpeta en la papelera
  Entonces devuelve node_in_trash
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `WriteInlineFile` con fakes: cada política, D5, cuota, reemplazo sin versionado (también si la política cambia entre la comprobación y el bloqueo) |
| Integración | Tool con el cliente del SDK, con y sin MRTR; contenido binario en base64; ningún log con el contenido |

## Notas de diseño
- `SourceMTime` = ahora; `MakeCurrent = true` como la subida interactiva (Q89) **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

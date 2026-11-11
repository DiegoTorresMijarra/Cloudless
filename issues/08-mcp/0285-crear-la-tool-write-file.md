---
id: 0285
titulo: Crear la tool write_file con contenido en la petición, cuota, D5 y las reglas de conflicto
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0004, ADR-0021, ADR-0036]
depende_de: [0145, 0284]
estado: pendiente
---

## Contexto
Decisión del usuario: `write_file` crea un fichero o una Versión nueva con el contenido en la petición, hasta 10 MiB (propuesta local), con `write`, cuota, D5 y las reglas de conflicto de E2/E5. Reemplazar sin versionado pierde la Versión actual: se confirma en dos capas **(decisión local)**. Ver [mcp.md §6.3](../../docs/modules/mcp.md#63-write_file-decisión-del-usuario) y [storage.md §14.1](../../docs/modules/storage.md#141-casos-de-uso-para-mcp).

## Alcance
- Caso de uso `WriteInlineFile` en Storage (SHA-256 en memoria, `StoreBlob`, `CommitVersion` con `NamePolicy` y `MakeCurrent = true` en `AddVersion`, cuota sin reserva, `ConfirmationRequired` si reemplaza sin versionado, comprobado otra vez bajo el bloqueo del `File`).
- Operación aprobable `storage.write_inline_file` (`TwoLayer`; guarda el contenido en base64 y su hash).
- Tool `write_file(parentId, name, content, encoding, onConflict)` con `onConflict` `fail` (por defecto), `keep_both` o `new_version`; `Mcp:WriteFile:MaxBytes` (10 MiB decodificados); clase de coste «cara» y presupuesto de 0266.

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

Escenario: reemplazo sin versionado
  Dado "config.txt" en una carpeta con el versionado desactivado y un cliente con MRTR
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

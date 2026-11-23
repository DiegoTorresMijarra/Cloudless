---
id: 0365
titulo: Confirmar la Ejecución con el manifiesto de metadatos, el volcado y el kit de recuperación
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0042, ADR-0040]
depende_de: [0363, 0364]
estado: pendiente
---

## Contexto
El volcado tiene que ser coherente con los Blobs del disco: solo se coloca al confirmar. Ver [replication.md §9.3](../../docs/modules/replication.md#93-ejecución-de-export-en-el-servidor), pasos 7–8, y [§8.3](../../docs/modules/replication.md#83-kit-de-recuperación).

## Alcance
- Metadatos en el manifiesto: `spaces`, `nodes`, `versions` y, en el servidor, `acl` con `IAuthorizationExportReads.ReadAclEntriesAsync` (fachada nueva de Authorization, sin principal, solo para Replication).
- Confirmación: si hay volcado y todos los Blobs del inventario están en el disco (árbol, CAS o papelera), coloca `db-dump/` y reescribe `dump_blobs`; `CommitAsync`; si falta alguno, no coloca el volcado y la Ejecución acaba `CompletedWithErrors` con `dump_not_committed`.
- `recovery-kit.txt` y `README.txt` regenerados (sin secretos).
- Relectura del marcador antes de confirmar (`Failed(marker_mismatch)` si cambió).

## Fuera de alcance
- Verificación (0369), restauración (0370).

## Criterios de aceptación
```gherkin
Escenario: volcado coherente
  Dada una Ejecución completa con volcado
  Cuando se confirma
  Entonces db-dump/ tiene el volcado nuevo, dump-info.json su suma y dump_blobs todos sus hashes

Escenario: Ejecución interrumpida
  Dado un volcado confirmado anterior
  Cuando la Ejecución nueva se corta antes de confirmar
  Entonces db-dump/ conserva el anterior y todos los Blobs que referencia siguen en el disco

Escenario: Destino del PC sin ACL
  Dado un Destino de un PC
  Cuando se escriben los metadatos
  Entonces la tabla acl queda vacía

Escenario: permiso denegado, secretos en el kit
  Cuando se genera recovery-kit.txt
  Entonces no contiene contraseñas, tokens, claves ni la cadena de conexión

Escenario: error, marcador cambiado
  Cuando el marcador cambia durante la Ejecución
  Entonces acaba Failed(marker_mismatch) y no se coloca el volcado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Orden de confirmación con el adaptador en memoria y fallos en cada paso |
| Integración | Export completo con volcado a un directorio temporal; búsqueda de secretos en el disco |

## Notas de diseño
- La ACL del manifiesto es informativa (se lee en su propia transacción); la exacta viaja en el volcado.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

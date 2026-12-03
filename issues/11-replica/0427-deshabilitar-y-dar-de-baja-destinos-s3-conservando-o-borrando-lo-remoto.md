---
id: 0427
titulo: Deshabilitar y dar de baja Destinos S3 conservando o borrando lo remoto
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0043]
depende_de: [0420, 0426]
estado: pendiente
---

## Contexto
Qué pasa con lo remoto cuando un Destino se deshabilita o se borra, y con Object Lock. Ver [replication-s3.md §15](../../docs/modules/replication-s3.md#15-reconciliación-conexión-relevo-y-baja).

## Alcance
- Deshabilitar: sin Ejecuciones, sin retenciones (liberadas en el acto) ni atraso; lo remoto no cambia.
- `UnregisterReplicaTarget` con `remote=keep` (por defecto): `Retired`, secretos y estado de réplica borrados; la PWA recuerda que el proveedor sigue cobrando y que el kit sigue sirviendo.
- Con `remote=delete` (prueba `replica_key` y `confirmName`): `Retiring`; Ejecución `RemoteDelete` que **aborta primero las subidas multiparte abiertas** del prefijo y borra el prefijo por lotes con arrendamiento (por versión si hay versionado); con Object Lock, lo retenido se reintenta a diario hasta su vencimiento; al quedar vacío, `Retired` y secretos borrados.
- Un Destino `ReadOnly` solo se da de baja con `remote=keep` (`409 target_read_only` con `delete`): nunca borra una réplica que no es suya.
- Con Ejecución activa → `export_run_active`.
- Auditoría `replication.replica.target.disabled`, `.retired` y `replication.replica.run.*` del borrado.

## Fuera de alcance
- PWA (0441).

## Criterios de aceptación
```gherkin
Escenario: subidas multiparte abiertas
  Dado un Destino con dos subidas multiparte abiertas
  Cuando se da de baja borrando lo remoto
  Entonces se abortan antes de borrar los objetos

Escenario: solo lectura
  Dado un Destino ReadOnly
  Cuando se da de baja con remote=delete
  Entonces 409 target_read_only y el proveedor no cambia

Escenario: baja conservando
  Dado un Destino Active
  Cuando el superadmin lo da de baja con remote=keep
  Entonces queda Retired, el prefijo sigue intacto y los secretos se han borrado

Escenario: baja borrando
  Dado un Destino sin Object Lock
  Cuando lo da de baja con remote=delete, el nombre escrito y una prueba replica_key
  Entonces el prefijo queda vacío y el Destino pasa a Retired

Escenario: baja borrando con Object Lock
  Dado objetos retenidos 20 días más
  Cuando se da de baja borrando
  Entonces el Destino queda Retiring y termina cuando vencen las retenciones

Escenario: nombre mal escrito
  Cuando se da de baja borrando con otro nombre
  Entonces 400 confirm_name_mismatch

Escenario: sin prueba
  Cuando se da de baja borrando sin reauthProof
  Entonces 403 reauthentication_required

Escenario: permiso denegado
  Dado un admin en su Sesión Pwa
  Cuando pide DELETE /api/replication/targets/{id}?remote=delete
  Entonces 403 superadmin_required y lo remoto no cambia

Escenario: deshabilitar libera las retenciones
  Dado un Destino con retenciones
  Cuando se deshabilita
  Entonces el GC ya no las ve y no se crean nuevas
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Con el motor local; Object Lock con el motor si lo admite o con un manejador de prueba |

## Notas de diseño
- La baja borrando no toca nada fuera del prefijo del Destino.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0197
titulo: Detectar los borrados con salvaguardas para orígenes no montados, cambiados o vacíos
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0031]
depende_de: [0196]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: un extraíble no montado se omite con `client_source_not_found` y **nunca** se propagan sus borrados; lo mismo con cualquier origen que no exista o esté vacío de forma sospechosa; las unidades de red quedan fuera del MVP. Un índice rehecho no propaga borrados. Ver [agente-pc.md §4.7](../../docs/modules/agente-pc.md#47-borrados-y-salvaguardas-de-los-orígenes).

## Alcance
- Sonda de la raíz de cada origen con la identidad del volumen (UUID o GUID, revisión del PR #14, B1) y tabla de resultados de §4.7 (`NotFound`, `Unsupported`, `Changed`, `SuspiciousEmpty`, `Ok`) con sus incidencias (`client_source_not_found`, `client_source_unsupported`, `client_source_changed`, `client_source_suspicious_empty`).
- Línea base por origen (`SourceState.Baseline`, `RootIdentity`): se fija o mantiene solo con un escaneo completo con sonda `Ok` (o `Changed`, que la rehace).
- Candidatos a borrado: `Confirmed`, no vistos en un escaneo completo con sonda `Ok`, fuera de directorios incompletos, con `StatAsync` «no existe» justo antes de enviarlos; olvido sin borrado de lo que pasa a estar excluido, de los orígenes retirados del Job y de los `ClientPath` cambiados.
- `deleteMode: keep` → sin borrados.

## Fuera de alcance
- Envío del plan y paso a `DeletionReported` (0198, 0199). Umbral de borrado masivo (lo aplica el servidor, 0121).

## Criterios de aceptación
```gherkin
Escenario: borrado normal
  Dado el origen "Docs" con línea base de 10 ficheros confirmados y deleteMode propagate
  Cuando se borra uno en el disco y se escanea
  Entonces ese fichero es el único candidato a borrado

Escenario: extraíble no montado
  Dado el origen "USB" = "E:\Fotos" con línea base de 500 ficheros y la unidad E: desconectada
  Cuando se prepara la Ejecución
  Entonces no hay candidatos a borrado de "USB", se anota client_source_not_found y el resto de orígenes sigue

Escenario: otro sistema de ficheros en el mismo punto de montaje y el mismo loop device (B1)
  Dado el origen "/mnt/disco" con línea base tomada sobre una imagen ext4 A montada con /dev/loop0
  Cuando se desmonta A, se monta otra imagen ext4 B distinta con el mismo /dev/loop0 en "/mnt/disco" y se escanea
  Entonces la sonda devuelve Changed (distinto UUID aunque st_dev coincida), se envían los ficheros de B sin ningún borrado y se anota client_source_changed

Escenario: error, origen vacío de forma sospechosa
  Dado el origen "Docs" con línea base de 300 ficheros y la carpeta vacía en el disco
  Cuando se escanea
  Entonces no hay candidatos a borrado, se anota client_source_suspicious_empty, la línea base no cambia y status explica que, si se vació a propósito, los ficheros se envían a la papelera desde la PWA

Escenario: índice reconstruido
  Dado el estado reconstruido tras una corrupción (sin línea base)
  Cuando se escanea un origen al que le faltan ficheros respecto al servidor
  Entonces no hay candidatos a borrado

Escenario: filtro nuevo no borra
  Dado a.log confirmado y un filtro nuevo exclude ["*.log"]
  Cuando se escanea
  Entonces a.log se olvida del índice y no es candidato a borrado

Escenario: permiso denegado en una subcarpeta
  Dado la subcarpeta "Docs/privada" ilegible en este escaneo, con 20 ficheros confirmados en la línea base
  Cuando se escanea
  Entonces ninguno de esos 20 es candidato a borrado

Escenario: unidad de red
  Dado un origen en una letra de unidad de red o en un montaje cifs, cuya sonda da Unsupported
  Cuando se prepara la Ejecución
  Entonces no se escanea y se anota client_source_unsupported
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Tabla de sondas y de candidatos con los fakes (cada fila de §4.7) |
| Integración | Linux: punto de montaje vacío con un `tmpfs` o un directorio de montaje simulado, cambio de identidad de la raíz (borrar y recrear la carpeta) y dos imágenes ext4 en el mismo *loop device* (en un runner con permisos de montaje; si no, con `mountinfo` y `/dev/disk/by-uuid` de prueba) |

## Notas de diseño
- **Nota de cambio de E7** (2026-11-10, revisión independiente del PR #16, B2): la comprobación final ya no es solo `StatAsync` del fichero. Un candidato solo se informa como borrado si una sonda nueva de la raíz (cacheada por lote) da `Ok` con la misma identidad que la línea base, la raíz se puede leer y la carpeta padre existe y no contiene el nombre (subiendo hasta la raíz si el padre falta); si no, «no se sabe» y sigue `Confirmed`. Escenario añadido a los tests: «Dado el origen "USB" con línea base y un candidato a borrado, cuando la memoria se extrae entre el escaneo y el envío del lote, entonces la sonda nueva da `NotFound` y no se envía ningún borrado». Regla en [agente-pc.md §19](../../docs/modules/agente-pc.md#19-ampliaciones-de-e7); no cambia el resto de este issue.
- La comprobación final con `StatAsync` evita borrar un fichero que reapareció entre el escaneo y el envío del lote.
- [Q100](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-09 (cambia lo aplicado): el servidor **rechaza** las rutas UNC al crear o editar un Job (0148, [backup.md §14.3](../../docs/modules/backup.md#143-formato-de-las-rutas-de-los-orígenes)); el agente sigue omitiendo con `client_source_unsupported` las letras de unidad de red y los montajes de red, que el servidor no puede detectar, y, por defensa, una ruta UNC que ya estuviera guardada. Nada cambia en este issue salvo el ejemplo del escenario.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

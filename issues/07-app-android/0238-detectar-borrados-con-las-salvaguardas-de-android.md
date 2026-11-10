---
id: 0238
titulo: Detectar borrados con las salvaguardas de permisos revocados, extraíbles desmontados y MediaStore que reindexa
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0013, ADR-0033]
depende_de: [0233, 0234, 0235, 0237]
estado: pendiente
---

## Contexto
Decisión del usuario: un árbol SAF revocado o un almacenamiento extraíble desmontado **nunca** propagan borrados; el análogo de B1 de E6. Reglas de [agente-pc.md §4.7](../../docs/modules/agente-pc.md#47-borrados-y-salvaguardas-de-los-orígenes) con las sondas de Android de [app-android.md §4.5 y §6.4](../../docs/modules/app-android.md#45-identidad-de-la-raíz-y-salvaguardas).

## Alcance
- Línea base por origen (y por volumen en MediaStore): se fija o mantiene solo con un escaneo completo y sonda `Ok` (o `Changed`, que la rehace).
- Candidatos a borrado (solo con `deleteMode: propagate`): `Confirmed`, no vistos en un escaneo completo con sonda `Ok` y `AccessState = Ok`, fuera de directorios incompletos y de volúmenes ausentes o con la versión de MediaStore cambiada, y con `confirmMissing` = **`Missing`** justo antes de enviar el lote según la **regla B2** (revisión del PR #16): sonda nueva de la raíz o del volumen (una por origen y volumen y lote) con la misma identidad, permiso vigente y carpeta padre listada sin el nombre. `Unknown` o `Present` → no se envía y la entrada sigue `Confirmed`.
- Un Documento SAF nunca produce borrados (U3, [app-android.md §4.5](../../docs/modules/app-android.md#45-identidad-de-la-raíz-y-salvaguardas)).
- API 29 sin modo heredado: los candidatos de MediaStore quedan en `Unknown` (B3).
- Incidencias: `client_source_not_found`, `client_source_unsupported`, `client_source_changed`, `client_source_suspicious_empty` y `client_source_access_lost`.
- Olvido sin borrado de lo excluido, de los orígenes retirados del Job y de los `clientPath` cambiados.

## Fuera de alcance
- Envío y `DeletionReported` (0239). Umbral de borrado masivo (lo aplica el servidor, 0121).

## Criterios de aceptación
```gherkin
Escenario: borrado normal en un árbol SAF
  Dado el origen "Documentos" con línea base de 10 ficheros y deleteMode propagate
  Cuando se borra uno y se escanea
  Entonces ese fichero es el único candidato a borrado

Escenario: error, permiso SAF revocado
  Dado el origen "Documentos" con línea base de 400 ficheros y el permiso revocado
  Cuando se prepara la Ejecución
  Entonces no hay candidatos a borrado, se anota client_source_access_lost y la línea base no cambia

Escenario: tarjeta SD extraída en Cámara y galería
  Dado fotos en interno/ y 800 en sd-1a2b-3c4d/ en la línea base y la tarjeta expulsada
  Cuando se escanea
  Entonces ninguna de las 800 es candidata a borrado y las de interno/ siguen las reglas normales

Escenario: MediaStore reindexa
  Dado la versión de external_primary cambiada desde la línea base y 50 fotos que la consulta aún no devuelve
  Cuando se escanea
  Entonces no hay candidatos a borrado en ese volumen, se anota client_source_changed y la línea base se rehace con lo escaneado

Escenario: permiso denegado parcial a las fotos
  Dado acceso parcial con 2 fotos visibles de 300 confirmadas
  Cuando se escanea
  Entonces no hay candidatos a borrado y se anota client_source_access_lost

Escenario: origen vacío de forma sospechosa
  Dado una ruta directa con línea base de 300 ficheros que ahora está vacía
  Cuando se escanea
  Entonces no hay candidatos, se anota client_source_suspicious_empty y el estado explica que, si se vació a propósito, se envía a la papelera desde la PWA

Escenario: fichero que reaparece antes de enviar
  Dado un candidato a borrado cuyo confirmMissing dice Present
  Cuando se va a enviar el lote
  Entonces se retira de los borrados

Escenario: error, tarjeta expulsada entre el escaneo y el lote
  Dado un árbol SAF de la tarjeta con 30 candidatos a borrado tras un escaneo completo
  Cuando la tarjeta se expulsa antes de enviar el lote
  Entonces la sonda nueva da NotFound, los 30 dan Unknown, no se envía ningún borrado y siguen Confirmed

Escenario: MediaStore con el volumen desmontado al comprobar
  Dado candidatos de sd-1a2b-3c4d tras un escaneo completo
  Cuando el volumen se desmonta antes de enviar el lote
  Entonces confirmMissing da Unknown para todos y no se envía ningún borrado

Escenario: API 29 sin modo heredado
  Dado Android 10 sin el modo heredado y una foto borrada de la galería
  Cuando se prepara la Ejecución con deleteMode propagate
  Entonces la foto no se envía como borrado y sigue Confirmed

Escenario: documento suelto que desaparece
  Dado un Documento SAF con deleteMode propagate cuyo fichero se borra
  Cuando se prepara la Ejecución
  Entonces no se envía ningún borrado y el estado del móvil dice que el documento falta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Cada fila de las tablas de app-android.md §4.3 y §4.5 con los dobles de 0227 |
| Integración (emulador) | Permiso revocado, tarjeta virtual expulsada (entre dos escaneos y entre el escaneo y el lote) y `pm clear` del proveedor de medios: ningún borrado; emulador con la API 29 sin modo heredado |

## Notas de diseño
- Las salvaguardas son la parte con más riesgo de pérdida de datos: sus tablas de casos van primero.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

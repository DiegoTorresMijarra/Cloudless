---
id: 0231
titulo: Implementar el cliente tus del motor con reanudación y límite de ancho de banda
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0010, ADR-0033]
depende_de: [0115, 0117, 0226]
estado: pendiente
---

## Contexto
ADR-0010 pide un cliente tus con reanudación. Como Q95 en E6, la propuesta es un cliente propio sobre OkHttp (Q105), que sí admite `PATCH`. Reglas de [cliente-dotnet.md §5](../../docs/modules/cliente-dotnet.md#5-cliente-tus) y cifras de [app-android.md §6.5](../../docs/modules/app-android.md#65-plan-cierre-y-subidas).

## Alcance
- `TusUploader` en `:engine`: creación con los cinco de ADR-0012 más `uploadId` ([ADR-0047](../../docs/adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md); base64 sin saltos), `PATCH` por trozos de `min(maxPatchBytes, 8 MiB, límite × 60 s)` con mínimo de 256 KiB (**propuesta local, a revisar con S3**), `HEAD` y reanudación desde `Upload-Offset`, `404` → recurso nuevo con el mismo `uploadId`, `409 upload_in_progress` → `Location` devuelta, `410` → `Gone`, último `PATCH` con `DeviceCloud-Upload-Result` o `460`, `503` → `finalize` tras `Retry-After`, respuesta perdida → `GET /api/uploads/{uploadId}`.
- Lectura desde `ReadHandle` del `SourceReader` por desplazamiento; limitador de cubo de fichas compartido para el límite de subida del Dispositivo.
- Cancelación cooperativa por trozos (`StopSignal`): el `PATCH` en curso se cancela y la siguiente vez se hace `HEAD`.
- Pasa la suite `TusServerContract` de E4 (0115) desde la JVM.

## Fuera de alcance
- Qué subir y cuántas a la vez (0240).

## Criterios de aceptación
```gherkin
Escenario: subida completa
  Dado una entrada upload de 20 MiB con su uploadId
  Cuando el motor la sube
  Entonces envía tres PATCH y el último devuelve created

Escenario: corte de red a mitad
  Dado un corte tras confirmar 8 MiB
  Cuando el motor reanuda
  Entonces hace HEAD, continúa desde 8 MiB y no reenvía bytes confirmados

Escenario: error, el fichero cambia durante la subida
  Dado un fichero que cambia tras calcular su hash
  Cuando termina la subida
  Entonces el resultado es HashMismatch (460) para que el motor haga replan

Escenario: recurso caducado
  Dado un recurso tus sin actividad desde hace más de 24 h
  Cuando el motor hace HEAD y recibe 404
  Entonces crea otro recurso con el mismo uploadId y empieza desde 0

Escenario: permiso denegado al finalizar
  Dado un último PATCH que responde 403 node_action_denied
  Cuando el motor lo recibe
  Entonces el resultado es Denied y no se reintenta

Escenario: parada a mitad de trozo
  Dado una StopSignal mientras se envía un trozo
  Cuando el motor para
  Entonces cancela el PATCH y la siguiente reanudación empieza con HEAD

Escenario: límite de ancho de banda
  Dado un límite de 1 MiB/s
  Cuando se suben 10 MiB
  Entonces la subida tarda al menos 9 s
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Cada camino con `mockwebserver`; limitador |
| Contrato | `TusServerContract` de 0115 contra el servidor tus de pruebas en contenedor, desde la JVM |

## Notas de diseño
- Las cifras de trozo y de paralelismo (`UploadChunkMaxBytes`, `MaxParallelUploads`) son propuestas locales que **ajusta 0258** con la medición S3 de 0006; 0257 solo las comprueba en el móvil real.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

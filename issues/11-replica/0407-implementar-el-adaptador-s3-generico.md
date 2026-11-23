---
id: 0407
titulo: Implementar el adaptador S3 genérico con perfiles, conexión protegida, CAS cifrado y lectura
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0015, ADR-0040, ADR-0044, ADR-0043, ADR-0005, ADR-0038]
depende_de: [0401, 0402, 0403]
estado: pendiente
---

## Contexto
Decisión del usuario: adaptador S3 genérico (endpoint, región, estilo de direcciones y credenciales) con perfiles. Formato remoto v1 en [replication.md §18.7](../../docs/modules/replication.md#187-formato-remoto-versión-1) y adaptadores en [§18.6](../../docs/modules/replication.md#186-adaptadores-previstos).

## Alcance
- `DeviceCloud.Adapters.Replication.S3` con `AWSSDK.S3` (el paquete de ADR-0005): `IReplicationTarget` (capacidades de §18.5), `IReplicaSession` e `IReplicaReaderFactory`.
- Cliente por Destino construido desde `S3ConnectionSpec` y los secretos, con el manejador HTTP de `DeviceCloud.OutboundHttp` (`HttpClientFactory` del SDK) y `PooledConnectionLifetime` de 5 min; firma SigV4; estilo de direcciones de ruta o de host virtual; reintentos del SDK desactivados (los gestiona 0408).
- Perfiles `Generic`, `Aws`, `BackblazeB2`, `Wasabi`, `CloudflareR2`, `SeaweedFs` y `RustFs` con sus valores por defecto ([§18.22](../../docs/modules/replication.md#1822-perfiles-de-proveedores-sin-probar)).
- Marcador `replica.json`: lectura estricta (≤ 64 KiB, JSON estricto, campos desconocidos ignorados, versión mayor → `remote_format_unsupported`) y escritura; objeto `keycheck`.
- `PutBlobAsync` en una sola petición para objetos de menos de `MultipartThreshold`, con el flujo cifrado de 0403 y el nombre HMAC; `HasBlobAsync` contra el estado de réplica (sin `HEAD`).
- Lector: marcador, listado paginado por área con `start-after` (`b/`, `m/`, `s/`, `c/`, `d/`), apertura y `HEAD` de un objeto, y con versionado `ListObjectVersions` y lectura por `versionId` (U2).
- `PurgeTrashAsync` con `DeleteObjects` por lotes de 1000 (con `Content-MD5` o checksum explícito, que la API exige) y caída a borrados sueltos si el perfil no lo admite; con versionado, por identificador de versión.
- **Checksums del SDK** (revisión del PR #23): `RequestChecksumCalculation` y `ResponseChecksumValidation` en `WHEN_REQUIRED` por defecto, configurables por perfil (`ChecksumMode`); la integridad se comprueba con el SHA-256 del contenido cifrado (enviado como checksum cuando el perfil lo admite) y nunca con el ETag.
- Escrituras condicionales (`If-None-Match: *`) disponibles para las confirmaciones cuando `ConditionalWrites` es cierto; un `412` se traduce a `conditional_write_conflict`.
- En el código, el nombre del contenedor que impone el SDK solo aparece en las llamadas al SDK, asignado desde `ContainerName`.
- Errores del proveedor traducidos a códigos propios (`credentials_rejected`, `container_not_found`, `clock_skew`, `provider_throttled`, `provider_unavailable`) sin copiar cuerpos de error en bruto a los logs.

## Fuera de alcance
- Multiparte y reintentos (0408), Object Lock (0409), test de conexión (0410), ejecución contra el motor local (0411).

## Criterios de aceptación
```gherkin
Escenario: escritura idempotente
  Dado un Blob ya subido
  Cuando se vuelve a llamar a PutBlobAsync con el mismo hash
  Entonces el objeto remoto es el mismo nombre y el contenido descifrado coincide

Escenario: nombre opaco
  Cuando se sube un Blob
  Entonces la clave remota empieza por b/ y no contiene su SHA-256

Escenario: credenciales rechazadas
  Dado un proveedor que responde 403 InvalidAccessKeyId
  Cuando se abre la sesión
  Entonces el resultado es credentials_rejected y los logs no contienen la clave secreta

Escenario: destino no permitido
  Dado un endpoint que resuelve a 169.254.169.254
  Cuando se abre la sesión
  Entonces no se envía ninguna petición y el resultado es destination_not_allowed

Escenario: marcador de una versión mayor
  Dado un replica.json con formatVersion 2
  Cuando se abre la sesión
  Entonces el resultado es remote_format_unsupported y no se escribe nada

Escenario: proveedor que no acepta checksums por defecto
  Dado un motor compatible que rechaza las cabeceras de checksum que el SDK añade por defecto
  Cuando se sube un Blob con el perfil SeaweedFs
  Entonces la subida funciona porque el SDK solo calcula checksums cuando la API los exige

Escenario: ETag que no es MD5
  Dado un objeto subido cuyo ETag no coincide con su MD5
  Cuando se comprueba su integridad
  Entonces se usa el SHA-256 propio y el objeto se da por bueno

Escenario: estilo de direcciones
  Dado el perfil CloudflareR2
  Cuando se construye el cliente
  Entonces usa direcciones por ruta y la región auto
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios | Construcción del cliente por perfil, traducción de errores, marcador estricto |
| Integración | Contra el motor S3 local del compose (cualquiera de los dos perfiles mientras S1 no decida) con transporte de prueba sin TLS |

## Notas de diseño
- Las pruebas contra proveedores reales están fuera (decisión del usuario).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

---
id: 0410
titulo: Probar la conexión al proveedor y documentar los perfiles de AWS, Backblaze B2, Wasabi y Cloudflare R2
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0044, ADR-0015, ADR-0038]
depende_de: [0409]
estado: pendiente
---

## Contexto
Decisiones del usuario: test de conexión en la UI de Destinos (ADR-0015), que también comprueba si el proveedor admite Object Lock; perfiles documentados sin probar. Ver [replication.md §18.9.1](../../docs/modules/replication.md#1891-test-de-conexión) y [§18.22](../../docs/modules/replication.md#1822-perfiles-de-proveedores-sin-probar).

## Alcance
- `IReplicaConnectionProbe` en el adaptador: los nueve pasos de §18.9.1 en orden, cada uno con estado y código, con `ProbeConnectionTimeout` (30 s); los objetos `t/<aleatorio>` se borran siempre. Incluye (revisión del PR #23):
  - **escrituras condicionales**: dos `PUT` con `If-None-Match: *`; si el segundo da `412`, `ConditionalWrites = true`;
  - **reglas de ciclo de vida** del contenedor: las que expiran o mueven objetos bajo el prefijo → `lifecycle_expires_objects` (el alta y el cambio de conexión se rechazan); `AbortIncompleteMultipartUpload` → bien; sin permiso para leerlas → aviso `lifecycle_unknown`;
  - **marcador**: presencia, instancia y última confirmación remota aceptada frente al estado local (`remoteAhead`, U5).
- Resultado sin credenciales ni cuerpos de error del proveedor.
- Guía `docs/setup/replica-s3.md`: crear el contenedor y unas credenciales con los permisos mínimos (listar, leer, escribir y borrar bajo el prefijo; retención si hay Object Lock; **sin** el permiso de saltarse la retención de `GOVERNANCE`), una regla de ciclo de vida `AbortIncompleteMultipartUpload` recomendada y ninguna que expire objetos, los perfiles con «sin probar», el coste mínimo de Wasabi, `https` y la lista permitida para un S3 de casa, y la regla de que el motor de Blobs del propio despliegue no vale.
- Fila de la guía en el índice de `docs/README.md`.

## Fuera de alcance
- El caso de uso y su límite de peticiones (0412). La pantalla (0437).

## Criterios de aceptación
```gherkin
Escenario: conexión correcta
  Dado el motor local con un contenedor y credenciales válidas
  Cuando se prueba la conexión
  Entonces todos los pasos salen ok y t/ queda vacío

Escenario: reloj desfasado
  Dado un proveedor cuya cabecera Date difiere 7 minutos
  Cuando se prueba la conexión
  Entonces el paso de hora sale clock_skew

Escenario: contenedor inexistente
  Cuando se prueba con un contenedor que no existe
  Entonces el paso de credenciales sale container_not_found y los siguientes no se ejecutan

Escenario: Object Lock
  Dado un contenedor con versionado y Object Lock
  Cuando se prueba la conexión
  Entonces objectLock.supported y objectLock.enabled son true

Escenario: ciclo de vida que expira objetos
  Dado un contenedor con una regla que expira objetos a los 30 días bajo el prefijo
  Cuando se prueba la conexión
  Entonces el paso de ciclo de vida sale lifecycle_expires_objects y el resultado no es ok

Escenario: escrituras condicionales
  Dado un proveedor que responde 412 al segundo PUT con If-None-Match
  Cuando se prueba la conexión
  Entonces conditionalWrites es true

Escenario: marcador ajeno
  Dado un prefijo con un replica.json de otra instancia
  Cuando se prueba en modo new
  Entonces marker.present es true y marker.foreign es true
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Pasos contra el motor local y con un manejador HTTP de prueba para los fallos |

## Notas de diseño
- La guía no promete nada de los proveedores: remite al test de conexión.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

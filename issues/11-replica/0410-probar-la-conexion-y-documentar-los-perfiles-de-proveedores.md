---
id: 0410
titulo: Probar la conexión al proveedor y documentar los perfiles de AWS, Backblaze B2, Wasabi y Cloudflare R2
epica: E11 Réplica
tipo: feature
tamaño: S
adrs: [ADR-0044, ADR-0015, ADR-0038]
depende_de: [0409]
estado: pendiente
---

## Contexto
Decisiones del usuario: test de conexión en la UI de Destinos (ADR-0015), que también comprueba si el proveedor admite Object Lock; perfiles documentados sin probar. Ver [replication.md §18.9.1](../../docs/modules/replication.md#1891-test-de-conexión) y [§18.22](../../docs/modules/replication.md#1822-perfiles-de-proveedores-sin-probar).

## Alcance
- `IReplicaConnectionProbe` en el adaptador: los siete pasos de §18.9.1 en orden, cada uno con estado y código, con `ProbeConnectionTimeout` (30 s); el objeto `t/<aleatorio>` se borra siempre.
- Resultado sin credenciales ni cuerpos de error del proveedor.
- Guía `docs/setup/replica-s3.md`: crear el contenedor y unas credenciales con los permisos mínimos (listar, leer, escribir y borrar bajo el prefijo; retención si hay Object Lock; sin permisos para saltarse la retención), los perfiles con «sin probar», el coste mínimo de Wasabi, `https` y la lista permitida para un S3 de casa, y la regla de que el motor de Blobs del propio despliegue no vale.
- Fila de la guía en el índice de `docs/README.md`.

## Fuera de alcance
- El caso de uso y su límite de peticiones (0412). La pantalla (0433).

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

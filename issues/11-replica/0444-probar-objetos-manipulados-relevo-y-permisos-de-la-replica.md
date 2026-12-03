---
id: 0444
titulo: Probar la réplica frente a objetos manipulados, la carrera del relevo y la matriz de permisos de toda la API
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0043, ADR-0044, ADR-0045, ADR-0025, ADR-0007]
depende_de: [0425, 0429, 0434, 0436]
estado: pendiente
---

## Contexto
Sale de dividir las pruebas de seguridad en la revisión del PR #23. Ver [replication-s3.md §23 y §24](../../docs/modules/replication-s3.md#24-seguridad).

## Alcance
- **Objetos manipulados**: Blob cambiado, cambiado de nombre, truncado o con datos sobrantes; segmento del manifiesto alterado; confirmación de un registro no aceptado; marcador con JSON hostil o enorme; manifiesto con nombres con `../` o caracteres de control → falla el descifrado o la validación, nunca se escribe fuera del destino; con versionado, se recupera la última versión buena.
- **Relevo**: dos instancias sobre la misma réplica con la carrera inyectada (el servidor relevado sube `c/` justo después del relevo), con y sin escrituras condicionales; el estado leído por un tercero solo incluye confirmaciones aceptadas.
- **Matriz de permisos** con superadmin Pwa, admin, user (con y sin `read`/`restore`), Token, OAuthClient y Device, sobre:
  - todas las rutas de `replication-s3.md` §18;
  - las tools de §19;
  - las superficies de E10 con Destinos S3 (0434), que responden `404 target_not_found`;
  - `GetReplicaRestore` y `CancelReplicaRestore` sobre un trabajo ajeno: `404 restore_not_found` salvo para quien lo pidió y el superadmin en Sesión `Pwa` (auditoría de coherencia, 2026-11-24, I14).
- **Restauración** (U3): un usuario sin `read` sobre un Nodo no puede restaurarlo aunque conozca su hash y el Blob esté en el servidor (*confused deputy*); el contenido restaurado siempre viene de la réplica.

## Fuera de alcance
- Secretos y SSRF (0443).

## Criterios de aceptación
```gherkin
Escenario: nombre hostil en el manifiesto
  Dado un manifiesto con un Nodo llamado "../../etc"
  Cuando se restaura su carpeta
  Entonces ValidateName lo rechaza y no se crea nada fuera del destino

Escenario: objeto sustituido por otro
  Dado el objeto del Blob A copiado en el proveedor sobre el nombre del Blob B
  Cuando se restaura B
  Entonces falla la autenticación y se intenta la versión anterior si hay versionado

Escenario: carrera del relevo
  Dado dos servidores sobre la misma réplica y el relevo justo antes de que el primero suba c/<n>
  Cuando un tercero aplica el manifiesto
  Entonces c/<n> del registro relevado se ignora

Escenario: confused deputy
  Dado luis sin read sobre un fichero cuyo Blob está en el servidor
  Cuando pide restaurar ese fichero desde la réplica
  Entonces 404 replica_node_not_found

Escenario: permiso denegado en todas las rutas
  Cuando cada tipo de principal llama a cada ruta y tool de la réplica y del export
  Entonces el resultado coincide con la matriz: superadmin Pwa en las de gestión, usuarios con restore y read en las de restauración, 404 en las de E10 con un Destino S3 y el 403 de su tabla en el resto
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Todo lo anterior con PostgreSQL, el motor S3 local y dos instancias de la aplicación |

## Notas de diseño
- Los nombres del manifiesto son datos no confiables aunque estén autenticados (los pudo escribir un servidor comprometido).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

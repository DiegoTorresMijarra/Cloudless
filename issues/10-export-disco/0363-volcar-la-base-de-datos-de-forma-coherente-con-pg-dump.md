---
id: 0363
titulo: Volcar la base de datos de forma coherente con pg_dump desde la instantánea del inventario
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0042, ADR-0019, ADR-0006]
depende_de: [0012, 0359, 0362]
estado: pendiente
---

## Contexto
ADR-0042: volcado en formato *custom* desde la misma instantánea, sin los datos de las tablas con secretos. Ver [replication.md §7](../../docs/modules/replication.md#7-volcado-de-la-base-de-datos).

## Alcance
- `IDatabaseDumper` en `Replication.Infrastructure`: `pg_dump --format=custom --snapshot=<id> --exclude-table-data=…` como proceso con `nice 19` e `ionice -c3`, salida al escritor de volcado de la sesión (temporal en el disco) con su SHA-256; credenciales por variables de entorno del proceso hijo, nunca en la línea de órdenes ni en el log.
- `GetToolInfoAsync`: versiones de `pg_dump` y del servidor; `Failed(dump_tool_too_old)` si la mayor de `pg_dump` es menor.
- Dockerfile del servidor (de 0012): cliente de PostgreSQL de la misma versión mayor que la imagen `postgres` del compose (hoy 17).
- `dump-info.json` (§7.2). Error del proceso → `Failed(dump_failed)` sin colocar nada.
- `DumpMaxDuration` (2 h, **propuesta local**, tiempo propio que se suma al `InventoryMaxDuration` de 0362: la transacción de la instantánea dura como mucho la suma de los dos) → se mata el proceso y `Failed(dump_timeout)`. Mientras el volcado corre, la transacción de la instantánea hace una consulta trivial cada minuto para no caer en un `idle_in_transaction_session_timeout` del servidor.
- Limitaciones documentadas en replication.md §7.2: `nice`/`ionice` no afectan al proceso del servidor de PostgreSQL y la instantánea retiene el horizonte de VACUUM mientras dura.

## Fuera de alcance
- Colocar el volcado al confirmar (0365), restaurarlo (0370).

## Criterios de aceptación
```gherkin
Escenario: volcado sin secretos
  Dado un servidor con Sesiones, claves de OpenIddict, anillo de Data Protection, un webhook y una suscripción Web Push
  Cuando se vuelca
  Entonces el fichero restaurado en una base vacía tiene esas tablas vacías y el resto con datos

Escenario: coherencia con el inventario
  Cuando se crea una Versión nueva mientras corre el volcado
  Entonces ni el inventario ni el volcado la contienen

Escenario: error, pg_dump antiguo
  Dado pg_dump 16 frente a un servidor 17
  Cuando empieza una Ejecución con volcado
  Entonces acaba Failed(dump_tool_too_old) sin escribir el volcado

Escenario: volcado demasiado largo
  Dado un DumpMaxDuration de 1 s en el test
  Cuando el volcado lo supera
  Entonces el proceso se detiene, la Ejecución acaba Failed(dump_timeout) y la transacción de la instantánea se cierra

Escenario: contraseñas fuera del volcado
  Cuando se restaura el volcado en una base vacía
  Entonces la tabla de credenciales de usuario está vacía

Escenario: permiso denegado, secretos en el log
  Cuando corre pg_dump
  Entonces ni la contraseña de la base de datos ni la cadena de conexión aparecen en logs ni en la auditoría
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Volcado con PostgreSQL 17 de Testcontainers: exclusiones, instantánea, versión, fallo del proceso, logs |

## Notas de diseño
- Añadir el cliente de PostgreSQL a la imagen es una decisión del agente (lo implica ADR-0019); se anota en el PR.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

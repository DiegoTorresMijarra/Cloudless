---
id: 0443
titulo: Probar que los secretos de la réplica no se filtran y que el endpoint no permite SSRF
epica: E11 Réplica
tipo: test
tamaño: M
adrs: [ADR-0043, ADR-0044, ADR-0038, ADR-0042, ADR-0046]
depende_de: [0406, 0427, 0430]
estado: pendiente
---

## Contexto
Tabla de amenazas de [replication.md §18.24](../../docs/modules/replication.md#1824-seguridad) y riesgos de [§18.23](../../docs/modules/replication.md#1823-riesgos-y-casos-límite). La revisión del PR #23 dividió las pruebas de seguridad: objetos manipulados, relevo y la matriz de permisos van en 0444.

## Alcance
- **Secretos**: una pasada completa con captura de logs, cuerpos del registro de peticiones, auditoría, avisos, respuestas de la API, el volcado y la salida `--json` de `restore-from-replica`:
  - alta con el kit en la respuesta, confirmación, «comprobar mi kit» y generación de un kit nuevo;
  - vínculos, Ejecuciones y reconciliación;
  - conectar en solo lectura y con relevo, y reconectar;
  - restauración y reconstrucción;
  - baja.

  Ninguno contiene la clave (Base32, hex, Base64) ni la clave secreta del proveedor; la respuesta del alta lleva `no-store`.
- **Robo del volcado**: con un volcado no se puede descifrar `ReplicationTargetSecret` (está vacía). El robo de la base de datos entera ya no es un riesgo residual: [Q133](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) se resolvió cifrando el anillo con un certificado de la instalación ([ADR-0046](../../docs/adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)), y lo prueba [0450](0450-probar-el-robo-de-la-base-de-datos-y-que-el-certificado-no-se-exporta.md), que reutiliza el buscador de secretos de este issue. Este issue ya no comprueba que el anillo esté en claro en la misma base de datos.
- **SSRF**: endpoints a *loopback*, enlace local y metadatos, IPv6 con IPv4 dentro, nombres que cambian de IP entre validar y conectar, redirecciones `3xx`, el motor de Blobs propio y la base de datos, todo rechazado sin peticiones; también desde `TestReplicaConnection` con un `targetId` y otro endpoint (exige `replica_key`) y desde `restore-from-replica`.

## Fuera de alcance
- Objetos manipulados, relevo y matriz de permisos (0444). Proveedores reales.

## Criterios de aceptación
```gherkin
Escenario: sin secretos
  Dado la pasada completa
  Cuando se buscan la clave y la clave secreta del proveedor en todo lo capturado
  Entonces no aparecen

Escenario: volcado sin secretos
  Dado un volcado de servidor completo de un servidor con Destinos S3
  Cuando se restaura en otro servidor
  Entonces ReplicationTargetSecret está vacía y los Destinos piden reconectar

Escenario: rebinding
  Dado un nombre que resuelve a una IP pública al validar y a 127.0.0.1 al conectar
  Cuando se abre una sesión
  Entonces la conexión se hace solo a la IP validada o no se hace

Escenario: permiso denegado, credenciales guardadas hacia otro endpoint
  Dado una Sesión Pwa robada del superadmin sin la contraseña
  Cuando prueba la conexión de un Destino con su targetId y un endpoint del atacante
  Entonces 403 reauthentication_required y no se envía nada a ese endpoint

Escenario: motor de Blobs propio
  Cuando se da de alta un Destino cuyo endpoint resuelve al motor de Blobs del despliegue, aunque esté en la lista permitida
  Entonces 400 destination_not_allowed
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Todo lo anterior con PostgreSQL, el motor S3 local y el conector falso de 0328 |

## Notas de diseño
- La búsqueda de la clave cubre también los mensajes de excepción y los *stack traces* capturados.
- El buscador de secretos se escribe reutilizable (patrones configurables), porque 0450 lo usa para buscar el certificado del anillo **(decisión local, Q133)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

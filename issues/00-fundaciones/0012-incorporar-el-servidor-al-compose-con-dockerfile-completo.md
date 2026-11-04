---
id: 0012
titulo: Incorporar el servidor al compose con su Dockerfile definitivo y configuración por entorno
epica: E0 Fundaciones
tipo: chore
tamaño: M
adrs: [ADR-0002, ADR-0003, ADR-0005, ADR-0018, ADR-0019]
depende_de: []
estado: pendiente
---

## Contexto
La Fase 0 dejó un Dockerfile multi-etapa mínimo (`src/Server/DeviceCloud.Host/Dockerfile`, solo `/health`) y un `deploy/docker-compose.yml` con PostgreSQL y los perfiles `seaweedfs`/`rustfs`, sin el servidor. Este issue completa el despliegue de la arquitectura §1 (`devicecloud-server` + `postgres` + `blobstore`).

## Alcance
- Añadir el servicio `devicecloud-server` al compose, `depends_on` con `condition: service_healthy` de PostgreSQL, healthcheck contra `/health`, usuario no root, sistema de ficheros de solo lectura salvo volúmenes de staging y datos.
- Mejorar el Dockerfile: caché de restore (copiar csproj antes), imagen final sin SDK, variables `ASPNETCORE_*`, etiqueta de versión y `LABEL org.opencontainers.*`.
- Configuración por variables de entorno (cadena de PostgreSQL, endpoint y credenciales del blobstore, ruta de staging de tus, exposición de red según ADR-0018) sin secretos en el repositorio; `deploy/.env.example` actualizado.
- Activar el bloque de montaje `/media` con `rslave` (ADR-0019) según el resultado del spike S4 (issue 0008): en cuanto haya resultado, descomentarlo con la ruta confirmada; si no lo hay, dejarlo comentado.
- Pinning de la etiqueta de imagen del blobstore elegido cuando exista el resultado del spike S1 (issue 0002).
- Perfil `proxy` con **Caddy** para el modo Internet de ADR-0018 (confirmado por el usuario en [Q12](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)): servicio `caddy` solo en ese perfil, `Caddyfile` en `deploy/` que termina TLS y reenvía al servidor, dominio por variable de entorno; el servidor no publica su puerto fuera de la red interna cuando el perfil está activo.
- **`ForwardedHeaders`** en el Host ([Q35](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): **desactivado por defecto**; se activa por configuración (`Network__ForwardedHeaders__Enabled`) y entonces solo se aceptan `X-Forwarded-For` y `X-Forwarded-Proto` de las direcciones declaradas en `Network__ForwardedHeaders__KnownProxies` / `KnownNetworks` (el perfil `proxy` da a Caddy una **IP fija** en la red interna con `ipv4_address` y la declara en `KnownProxies`, no la subred en `KnownNetworks`; `ForwardLimit = 1`, de modo que solo cuenta la entrada que añade Caddy). Activado con las dos listas vacías, el Host no arranca. Con `Identity:LockoutScope = AccountAndSourceAddress`, el Host exige `Enabled = true` y listas no vacías (0073). De esta dirección dependen el límite de peticiones, el bloqueo por dirección (0073) y `SourceAddress` en auditoría.
- `docker compose config` y arranque corto en CI (job opcional) para cada perfil.

## Fuera de alcance
- Migraciones de base de datos y arranque de módulos (cada épica).
- Modo VPN (Tailscale en el host, ADR-0018).

## Criterios de aceptación
```gherkin
Escenario: el stack completo arranca
  Dado deploy/.env copiado de .env.example con valores de prueba
  Cuando se ejecuta docker compose --profile rustfs up -d --wait
  Entonces postgres, blobstore y devicecloud-server quedan healthy y GET /health responde 200

Escenario: el servidor espera a PostgreSQL
  Dado PostgreSQL detenido
  Cuando se arranca solo devicecloud-server
  Entonces compose espera a que PostgreSQL esté healthy antes de iniciarlo

Escenario: configuración incompleta
  Dado .env sin POSTGRES_PASSWORD
  Cuando se ejecuta docker compose config
  Entonces falla con un mensaje que indica la variable que falta

Escenario: ejecución sin privilegios
  Dado el contenedor del servidor
  Cuando se inspecciona su usuario y su sistema de ficheros
  Entonces corre como usuario no root, sin permisos de escritura fuera de los volúmenes declarados

Escenario: dos perfiles de blobstore a la vez
  Dado los perfiles seaweedfs y rustfs activados juntos
  Cuando se ejecuta docker compose config
  Entonces el fichero documenta que son excluyentes (mismo puerto) y la validación del arranque falla de forma explícita por puerto ocupado

Escenario: perfil proxy con Caddy
  Dado deploy/.env con el dominio de prueba y los perfiles rustfs y proxy
  Cuando se ejecuta docker compose --profile rustfs --profile proxy up -d --wait
  Entonces caddy queda en marcha, GET /health a través de Caddy responde 200 y el servidor no publica su puerto fuera de la red interna

Escenario: X-Forwarded-For de un origen que no es de confianza
  Dado ForwardedHeaders activado con KnownProxies = la dirección de Caddy
  Cuando una petición llega directamente al servidor desde otra dirección con X-Forwarded-For
  Entonces el Host ignora la cabecera y la dirección de origen es la de la conexión

Escenario: X-Forwarded-For falsificado a través de Caddy
  Dado el perfil proxy con Caddy en su IP fija declarada en KnownProxies y ForwardLimit = 1
  Cuando un cliente envía a Caddy una petición con X-Forwarded-For: 203.0.113.9
  Entonces el Host ve como dirección de origen la IP real del cliente que añade Caddy, no 203.0.113.9

Escenario: ForwardedHeaders desactivado por defecto
  Dado una configuración sin la sección Network
  Cuando llega una petición con X-Forwarded-For
  Entonces el Host ignora la cabecera

Escenario: ForwardedHeaders activado sin proxies de confianza
  Dado Network__ForwardedHeaders__Enabled = true y KnownProxies y KnownNetworks vacías
  Cuando arranca el Host
  Entonces no arranca y el mensaje indica que hay que declarar los proxies de confianza
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Test de humo con Testcontainers/compose: arranque del contenedor construido desde el Dockerfile y `/health`; `ForwardedHeaders` (desactivado, proxy de confianza, origen no confiable, configuración inválida) con `WebApplicationFactory` |
| CI | `docker compose config` con cada perfil, incluido `proxy` |

## Notas de diseño
- Compose único con perfiles `seaweedfs` y `rustfs`, que usan el mismo puerto S3 y el alias de red `blobstore`, y perfil `proxy` (decisión del usuario en Q12, resuelta).
- Nombres de los ajustes `Network:ForwardedHeaders:*`: decisión local. La PWA la sirve el propio Host (Q30, issue 0035); no hace falta otro contenedor para ella.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)

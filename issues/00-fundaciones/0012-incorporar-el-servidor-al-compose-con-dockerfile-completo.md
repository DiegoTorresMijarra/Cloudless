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
- Opcional detrás de un perfil `proxy`: Caddy para el modo internet de ADR-0018 (solo si el usuario lo confirma; añade un servicio).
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
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Test de humo con Testcontainers/compose: arranque del contenedor construido desde el Dockerfile y `/health` |
| CI | `docker compose config` con cada perfil |

## Notas de diseño
- Los perfiles seaweedfs y rustfs usan el mismo puerto S3 y el alias de red `blobstore`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
